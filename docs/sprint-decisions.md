# Sprint decision records

## Keep the schedule refresh

Keep the daily schedule's five-second refresh and its pause control. SignalR is outside the sprint scope. Schedule changes become visible on the next successful refresh, and the booking operation still decides whether a slot is free when the user submits.

## Keep follow-up notes about scheduling

The clinician may enter an optional note of at most 200 characters for reception, such as a time preference. The field supports booking and excludes clinical notes. Store the note encrypted and omit it from audit summaries and management figures.

## Use a shared protection key ring

E4 stores the ASP.NET Core Data Protection key ring in the same MySQL database as the protected data. All app instances for that deployment use that ring, the same application name, and the existing protection purposes. Outside Development and Testing, startup requires `DataProtection:CertificatePath` so new keys are encrypted with the deployment certificate before storage. Development can use the database without a certificate. Testing uses ephemeral keys. Configuring a certificate does not re-encrypt existing key rows or backups. Keep the database and key ring together in backup and recovery. Follow the cutover and certificate instructions when preparing a deployment. [Shared protection keys and backup](../README.md#shared-protection-keys-and-backup)
