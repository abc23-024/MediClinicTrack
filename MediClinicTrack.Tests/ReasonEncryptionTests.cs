using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Tests;

// US02 task 2.4: the reason for visit is encrypted at rest. All text below is synthetic.
public class ReasonEncryptionTests
{
    private static IDataProtector NewProtector() =>
        new EphemeralDataProtectionProvider().CreateProtector(ApplicationDbContext.ReasonProtectionPurpose);

    [Fact]
    public void StoredValue_IsMarkedEncrypted_AndDoesNotContainTheText()
    {
        var protector = NewProtector();

        var stored = ProtectedTextConverter.Protect(protector, "Synthetic sore throat for three days");

        Assert.StartsWith(ProtectedTextConverter.Prefix, stored);
        Assert.DoesNotContain("sore throat", stored, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EncryptedValue_DecryptsBackToTheOriginalText()
    {
        var protector = NewProtector();
        var text = "Synthetic follow-up: ñ, é, 中文 and emoji 🙂";

        var stored = ProtectedTextConverter.Protect(protector, text);

        Assert.Equal(text, ProtectedTextConverter.Unprotect(protector, stored));
    }

    [Fact]
    public void SameText_EncryptsDifferentlyEachTime()
    {
        // So identical reasons can't be spotted by comparing rows in the database.
        var protector = NewProtector();

        var first = ProtectedTextConverter.Protect(protector, "Synthetic cough");
        var second = ProtectedTextConverter.Protect(protector, "Synthetic cough");

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void OlderPlainTextRows_StillDisplay()
    {
        Assert.Equal("Synthetic old request", ProtectedTextConverter.Unprotect(NewProtector(), "Synthetic old request"));
    }

    [Fact]
    public void TextFromAnotherComputer_ShowsAMessage_InsteadOfCrashing()
    {
        var stored = ProtectedTextConverter.Protect(NewProtector(), "Synthetic headache");

        // A second provider has different keys, like a different laptop.
        Assert.Equal(ProtectedTextConverter.UnreadableText, ProtectedTextConverter.Unprotect(NewProtector(), stored));
    }

    [Fact]
    public void LongestAllowedReason_FitsTheColumn()
    {
        // 500 characters is the form's limit; 3-byte characters give the longest ciphertext.
        var stored = ProtectedTextConverter.Protect(NewProtector(), new string('中', 500));

        var column = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        using var db = new ApplicationDbContext(column);
        var maxLength = db.Model.FindEntityType(typeof(AppointmentRequest))!
            .FindProperty(nameof(AppointmentRequest.Reason))!.GetMaxLength();

        Assert.True(stored.Length <= maxLength, $"{stored.Length} characters won't fit in {maxLength}.");
    }

    [Fact]
    public async Task SavingAndLoadingThroughEf_GivesBackThePlainText()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var keys = new EphemeralDataProtectionProvider();

        await using (var db = new ApplicationDbContext(options, keys))
        {
            db.Facilities.Add(new Facility { Id = 1, Name = "Test Clinic", Location = "Test Town", IsActive = true });
            db.Patients.Add(new Patient { Id = 1, FullName = "Test Patient One", IdType = "Omang", IdNumber = "TEST0001", ApplicationUserId = "test-user-1" });
            db.AppointmentRequests.Add(new AppointmentRequest
            {
                TrackingReference = "MCT-TEST-0001",
                PatientId = 1,
                FacilityId = 1,
                TargetDate = new DateOnly(2026, 12, 10),
                Reason = "Synthetic rash on arm"
            });
            await db.SaveChangesAsync();
        }

        await using (var db = new ApplicationDbContext(options, keys))
        {
            var saved = await db.AppointmentRequests.SingleAsync();
            Assert.Equal("Synthetic rash on arm", saved.Reason);
        }
    }
}
