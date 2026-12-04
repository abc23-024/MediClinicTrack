# MediClinicTrack – rules for Claude Code

Student group project (CET3007 / ASE): a PROTOTYPE web-based appointment and
follow-up system for a network of community clinics. Synthetic data only.
This folder is Phenyo's prototype branch (`prototype/phenyo-dashboards`),
built to demo to the team. It is NOT merged to `main` without team agreement.

## Stack (do not change)
- C# / .NET 9, ASP.NET Core MVC with Razor views (server-rendered HTML).
- ASP.NET Core Identity for login, roles, lockout. Pages under `Areas/Identity`.
- MySQL 8.4 through EF Core + Pomelo. Bootstrap for layout. A little plain JavaScript is fine.
- NO React, NO single-page framework, NO new JavaScript build tools.
- Do not add NuGet packages without asking first.

## Roles (exactly five, created at start-up in `Data/SeedData.cs`)
Patient, Receptionist, Clinician, Manager, Admin. One role per account.

## Security rules (always)
- Every controller/page checks the role ON THE SERVER with `[Authorize(Roles = "...")]`.
  Hiding a menu link is not security.
- A user must only see records that belong to them (check ownership in code, not just the URL).
- Nobody self-registers as staff. Only Admin creates staff accounts.
  New staff accounts get `MustChangePassword = true` so they set their own password at first login.
- Accounts are deactivated (`IsActive = false`), never deleted.
- Never log or display passwords. No real names, ID numbers or phone numbers in code or test data.
- Keep existing security code in `Security/` (bcrypt hasher, common-password check,
  must-change-password middleware, AppSignInManager) working. Don't bypass it.

## Database rules (important)
- DO NOT edit, delete or regenerate anything in `Migrations/`.
- This prototype should need NO new tables or columns. If a change seems to need one,
  STOP and explain why instead of adding a migration.
- `ApplicationUser` has IsActive, CreatedAt, MustChangePassword.
  `Patient` (FullName, IdType, IdNumber, DateOfBirth as DateOnly, MobileNumber) is linked
  one-to-one to ApplicationUser; IdType + IdNumber is unique.

## Code structure
- One controller per area of work (e.g. `AdminController`, `ReceptionController`, `DashboardController`).
- Keep controllers thin; put rules (duplicate checks, role assignment) in a service class under `Services/`.
- Pass small view models to views, never database entities.
- Every form: visible `<label>` for each field, error message next to the field,
  works with keyboard only, usable at 360 px phone width.

## Tests (required for every change)
- Test project: `MediClinicTrack.Tests` (xUnit, `TestAppFactory` uses an in-memory database).
- For every new page add tests that: the right role gets in; every other role is refused;
  a signed-out user is sent to the login page.
- Run `dotnet build` and `dotnet test` before saying a task is done. Report the test summary line.

## How to work with Phenyo
- Phenyo is the Testing Lead and a frontend-focused developer, still learning ASP.NET.
  Explain what you changed in plain words, file by file, and how to check it in the browser.
- Do one feature at a time. Stop at the end of each feature and wait.
- Do not run git commit or git push. Phenyo commits himself.
