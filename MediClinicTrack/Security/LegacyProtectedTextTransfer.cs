using System.Security.Cryptography;
using MediClinicTrack.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace MediClinicTrack.Security;

// Run once per original key ring during cutover. Ciphertext already on the shared ring is skipped.
internal static class LegacyProtectedTextTransfer
{
    public static async Task<int> RunAsync(IServiceProvider services, string applicationName)
    {
        using var legacyServices = new ServiceCollection().AddLogging()
            .AddDataProtection().SetApplicationName(applicationName).Services.BuildServiceProvider();
        var legacy = legacyServices.GetRequiredService<IDataProtectionProvider>();

        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var shared = scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>();
        var reasons = await db.Database.SqlQuery<StoredText>(
            $"SELECT Id, Reason AS Ciphertext FROM AppointmentRequests WHERE Reason LIKE 'enc1:%'").ToListAsync();
        var notes = await db.Database.SqlQuery<StoredText>(
            $"SELECT Id, Note AS Ciphertext FROM FollowUps WHERE Note LIKE 'enc1:%'").ToListAsync();

        var reasonResult = await TransferAsync(reasons, ApplicationDbContext.ReasonProtectionPurpose,
            (row, ciphertext) => db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE AppointmentRequests SET Reason = {ciphertext} WHERE Id = {row.Id} AND BINARY Reason = {row.Ciphertext}"));
        var noteResult = await TransferAsync(notes, ApplicationDbContext.FollowUpNoteProtectionPurpose,
            (row, ciphertext) => db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE FollowUps SET Note = {ciphertext} WHERE Id = {row.Id} AND BINARY Note = {row.Ciphertext}"));
        Console.WriteLine($"Transferred {reasonResult.Updated} appointment reasons and {noteResult.Updated} follow-up notes. " +
            $"Still to verify: {reasonResult.Remaining} reasons and {noteResult.Remaining} notes.");
        return reasonResult.Remaining + noteResult.Remaining == 0 ? 0 : 1;

        async Task<(int Updated, int Remaining)> TransferAsync(
            List<StoredText> rows, string purpose, Func<StoredText, string, Task<int>> update)
        {
            var localProtector = legacy.CreateProtector(purpose);
            var sharedProtector = shared.CreateProtector(purpose);
            var updated = 0;
            var remaining = 0;
            foreach (var row in rows)
            {
                if (!row.Ciphertext.StartsWith(ProtectedTextConverter.Prefix, StringComparison.Ordinal))
                    continue;

                var payload = row.Ciphertext[ProtectedTextConverter.Prefix.Length..];
                if (TryRead(sharedProtector, payload) is not null)
                    continue;

                var plaintext = TryRead(localProtector, payload);
                if (plaintext is null)
                {
                    remaining++;
                    continue;
                }

                var affected = await update(row, ProtectedTextConverter.Protect(sharedProtector, plaintext));
                updated += affected;
                remaining += 1 - affected;
            }
            return (updated, remaining);
        }
    }

    private static string? TryRead(IDataProtector protector, string ciphertext)
    {
        try
        {
            return protector.Unprotect(ciphertext);
        }
        catch (Exception error) when (error is CryptographicException or FormatException)
        {
            return null;
        }
    }

    private sealed class StoredText
    {
        public int Id { get; set; }
        public string Ciphertext { get; set; } = string.Empty;
    }
}
