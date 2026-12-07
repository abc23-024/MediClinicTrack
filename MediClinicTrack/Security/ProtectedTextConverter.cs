using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace MediClinicTrack.Security;

// US02 task 2.4: encrypts a text column at rest with ASP.NET Core Data Protection.
//
// EF Core runs this on every save and every read, so the rest of the code keeps working
// with plain strings, while the database only ever holds "enc1:" + ciphertext.
//
// Rules for columns that use it:
// - Never filter or sort on them in a query (e.g. Where(r => r.Reason == x)). Each
//   encryption gives different ciphertext, so such a query silently matches nothing.
//   Load the rows first and compare in memory if you really need to.
// - The keys live on each computer (see Program.cs), so encrypted text made on one
//   laptop can't be read on another. That shows as UnreadableText instead of a crash.
public sealed class ProtectedTextConverter : ValueConverter<string, string>
{
    // Marks encrypted values, so rows saved before encryption was added still display.
    public const string Prefix = "enc1:";

    public const string UnreadableText = "[This text can't be read on this computer]";

    public ProtectedTextConverter(IDataProtector protector)
        : base(
            plain => Protect(protector, plain),
            stored => Unprotect(protector, stored))
    {
    }

    public static string Protect(IDataProtector protector, string plain) =>
        Prefix + protector.Protect(plain);

    public static string Unprotect(IDataProtector protector, string stored)
    {
        // Saved before task 2.4: plain (synthetic) text, shown as it is.
        if (!stored.StartsWith(Prefix, StringComparison.Ordinal))
            return stored;

        try
        {
            return protector.Unprotect(stored[Prefix.Length..]);
        }
        catch (CryptographicException)
        {
            // Made with another computer's keys, or the keys were deleted.
            return UnreadableText;
        }
    }
}
