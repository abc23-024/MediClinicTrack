using MediClinicTrack.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace MediClinicTrack.Security;

// Makes the tokens inside a new staff member's "set your password" link.
//
// - Valid for 15 minutes (set in Program.cs), separate from the 60-minute forgot-password links.
// - One use only: the token includes the user's security stamp, and setting the password
//   changes the stamp, so the same link stops working straight after it is used.
//   Making a new link also changes the stamp, which cancels any older link.
// - Nothing is stored: the token is encrypted with ASP.NET Data Protection, so no new table.
public class SetPasswordTokenProvider : DataProtectorTokenProvider<ApplicationUser>
{
    public const string ProviderName = "SetPassword";
    public const string Purpose = "StaffSetPassword";

    public SetPasswordTokenProvider(
        IDataProtectionProvider dataProtectionProvider,
        IOptions<SetPasswordTokenProviderOptions> options,
        ILogger<DataProtectorTokenProvider<ApplicationUser>> logger)
        : base(dataProtectionProvider, options, logger)
    {
    }
}

public class SetPasswordTokenProviderOptions : DataProtectionTokenProviderOptions
{
}
