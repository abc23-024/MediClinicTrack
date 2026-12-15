# MediClinicTrack

Clinic appointment management system (CET3007 group project).

## What you need
- .NET SDK 10.0 (the version in MediClinicTrack.csproj)
- MySQL Community Server 8.4 LTS
- Git
- The dotnet-ef tool: `dotnet tool install --global dotnet-ef`

## Database setup
Run `db/setup.sql` in MySQL. Use your own password in place of YOUR_PASSWORD.

## Connection string
Run these from the MediClinicTrack project folder. Passwords are never committed to Git.

    dotnet user-secrets set "ConnectionStrings:DefaultConnection" "server=localhost;port=3306;database=mediclinictrack;user=mct_app;password=YOUR_PASSWORD"
    dotnet user-secrets set "SeedAdmin:Email" "your-admin-email"
    dotnet user-secrets set "SeedAdmin:Password" "your-admin-password"

## Run it
From the repository folder:

    cd MediClinicTrack
    dotnet ef database update
    dotnet run

## Run the tests
From the repository folder:

    dotnet test

## How we work
- Branches: `feature/US01-registration`, `fix/login-error-message`
- Commit messages start with the story ID, e.g. `US01: add ID type to registration form`
- One branch per task, merged through a pull request with 1 review
- Never push straight to main
- No passwords or connection strings in Git. Use user secrets.
- Pull main before starting each task

## Problems people hit
(Add here as teammates report them.)

## Shared protection keys and backup

Apply the EF migration before starting the updated app. Point each instance of the same deployment at the same MySQL database. For every environment except Development and Testing, configure the same private-key certificate on all instances using `DataProtection__CertificatePath` and provide `DataProtection__CertificatePassword` through the deployment secret store. Configure the certificate before the first instance writes keys. The certificate protects the key material stored in MySQL, so restrict access to both MySQL and its backups. Back up the complete database, including `DataProtectionKeys`, with the encrypted records. Store the certificate and its credentials separately with restricted access. Keep retired keys and certificates for recovery, and test a restore on an isolated instance by opening a known appointment reason and follow-up note.

For an existing database, stop the old app instances after backing up the database and the original user-profile key rings. After applying the migration, run the command below under each Windows account or host identity that previously encrypted reasons or notes. It rewrites readable values to use the shared key ring and reports only counts. Rerun it until it reports zero remaining values. Records whose original keys are missing require recovery from the original key-ring backup. Start the updated app after the transfer. Users should sign in again and request new password links if they had an old one.

```powershell
dotnet run --project MediClinicTrack -- --transfer-local-protected-text
```
