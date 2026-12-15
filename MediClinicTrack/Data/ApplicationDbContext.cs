using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using MediClinicTrack.Models;
using MediClinicTrack.Security;

namespace MediClinicTrack.Data
{
    public class ApplicationDbContext : IdentityDbContext<ApplicationUser>
    {
        // US02 task 2.4: purpose string for the reason-for-visit encryption. Changing it
        // makes every saved reason unreadable, so don't.
        public const string ReasonProtectionPurpose = "MediClinicTrack.AppointmentRequest.Reason.v1";

        // Task C1: purpose string for the follow-up note. Same rule: never change it.
        public const string FollowUpNoteProtectionPurpose = "MediClinicTrack.FollowUp.Note.v1";

        private readonly IDataProtectionProvider _dataProtection;

        // The app always passes the real Data Protection provider (from dependency injection).
        // Only tests create the context by hand; they get throwaway keys that last as long
        // as the test run.
        public ApplicationDbContext(
            DbContextOptions<ApplicationDbContext> options,
            IDataProtectionProvider? dataProtection = null)
            : base(options)
        {
            _dataProtection = dataProtection ?? new EphemeralDataProtectionProvider();
        }

        public DbSet<Patient> Patients { get; set; }

        public DbSet<Facility> Facilities { get; set; }
        public DbSet<Practitioner> Practitioners { get; set; }
        public DbSet<WorkingHours> WorkingHours { get; set; }
        public DbSet<Appointment> Appointments { get; set; } //for the Appointments
        public DbSet<AppointmentRequest> AppointmentRequests { get; set; }
        public DbSet<FollowUp> FollowUps { get; set; }
        public DbSet<DataProtectionKey> DataProtectionKeys { get; set; }

        public DbSet<AuditEntry> AuditEntries { get; set; }

        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);

            // Your Patient Table Rules
            builder.Entity<Patient>()
                .HasIndex(p => new { p.IdType, p.IdNumber })
                .IsUnique();

            builder.Entity<Patient>()
                .HasOne(p => p.ApplicationUser)
                .WithOne()
                .HasForeignKey<Patient>(p => p.ApplicationUserId)
                // Deleting a user must not silently delete their patient record (US08-3:
                // accounts with history are deactivated, not deleted).
                .OnDelete(DeleteBehavior.Restrict);

            // added for the relationship with ApplicationUser
            builder.Entity<Practitioner>()
                .HasOne(p => p.ApplicationUser)
                .WithOne()
                .HasForeignKey<Practitioner>(p => p.ApplicationUserId)
                .OnDelete(DeleteBehavior.Restrict); // Don't delete practitioner if user is deleted

            // Audit log: newest first is the usual question, so index the time.
            // Restrict: deleting an account must never wipe its history.
            builder.Entity<AuditEntry>(e =>
            {
                e.HasIndex(a => a.OccurredAt);
                e.Property(a => a.Action).HasConversion<string>().HasMaxLength(40);
                e.HasOne(a => a.ActorUser).WithMany().HasForeignKey(a => a.ActorUserId)
                    .OnDelete(DeleteBehavior.Restrict);
                e.HasOne(a => a.TargetUser).WithMany().HasForeignKey(a => a.TargetUserId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            // US03: facilities and practitioners are deactivated (IsActive = false), never
            // deleted, so a delete must not silently wipe practitioners or their working hours.
            builder.Entity<Practitioner>()
                .HasOne(p => p.Facility)
                .WithMany()
                .HasForeignKey(p => p.FacilityId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.Entity<WorkingHours>()
                .HasOne(w => w.Practitioner)
                .WithMany()
                .HasForeignKey(w => w.PractitionerId)
                .OnDelete(DeleteBehavior.Restrict);

            // US04.1: Prevent duplicate bookings for the same practitioner and appointment start time.
            builder.Entity<Appointment>(e =>
            {
                // Configure appointment status.
                e.Property(a => a.Status)
                    .HasMaxLength(20)
                    .IsRequired()
                    .HasDefaultValue(AppointmentStatuses.Scheduled)
                    .IsConcurrencyToken();

                // A3: Retain the cancellation reason.
                e.Property(a => a.CancellationReason)
                    .HasMaxLength(200);

                // Cancelled appointments do not occupy booking slots.
                // MySQL allows multiple NULL values in a unique index.
                e.Property(a => a.OccupiedStartTime)
                    .HasComputedColumnSql(
                        "CASE WHEN `Status` = 'Cancelled' " +
                        "THEN NULL ELSE `StartTime` END",
                        stored: true);

                // Prevent duplicate non-cancelled appointments
                // for the same practitioner and start time.
                e.HasIndex(a => new
                {
                    a.PractitionerId,
                    a.OccupiedStartTime
                })
                .IsUnique()
                .HasDatabaseName(
                    "UX_Appointments_Practitioner_OccupiedStartTime");

                // Non-unique index for efficient schedule queries.
                e.HasIndex(a => new
                {
                    a.PractitionerId,
                    a.StartTime
                })
                .IsUnique(false)
                .HasDatabaseName(
                    "IX_Appointments_Practitioner_StartTime");

                // Restrict appointment status to supported values.
                e.ToTable("Appointments", table =>
                {
                    table.HasCheckConstraint(
                        "CK_Appointments_Status",
                        "`Status` IN ('Scheduled', 'Completed', " +
                        "'Missed', 'Cancelled')");
                });

                // Existing patient relationship - unchanged.
                e.HasOne(a => a.Patient)
                    .WithMany()
                    .HasForeignKey(a => a.PatientId)
                    .OnDelete(DeleteBehavior.Restrict);

                // Existing practitioner relationship - unchanged.
                e.HasOne(a => a.Practitioner)
                    .WithMany()
                    .HasForeignKey(a => a.PractitionerId)
                    .OnDelete(DeleteBehavior.Restrict);

                // Task B2: optional one-to-one link to the confirmed request (unique index).
                e.HasOne(a => a.AppointmentRequest)
                    .WithOne()
                    .HasForeignKey<Appointment>(a => a.AppointmentRequestId)
                    .OnDelete(DeleteBehavior.Restrict);
                e.HasIndex(a => a.AppointmentRequestId).IsUnique();
            });

            // US02: appointment requests (original table by Munashe, PR #22).
            builder.Entity<AppointmentRequest>(e =>
            {
                // Patients quote this at reception, so it must point to one request only.
                e.HasIndex(r => r.TrackingReference).IsUnique();

                e.Property(r => r.Status)
                    .HasMaxLength(20)
                    .IsRequired()
                    .HasDefaultValue(AppointmentRequestStatuses.Pending)
                    // US05 task 5.2: a concurrency token, so saving a status change runs
                    // "UPDATE ... WHERE Status = <the value we read>". If two receptionists
                    // confirm the same request at once, the second save fails instead of
                    // silently overwriting. No new column: it only changes the UPDATE.
                    .IsConcurrencyToken();

                // US02 task 2.4: the reason is encrypted at rest. The patient still types at
                // most 500 characters (AppointmentRequestInput), but the encrypted form is
                // longer: up to about 2,100 characters for 500 non-English characters.
                e.Property(r => r.Reason)
                    .HasConversion(new ProtectedTextConverter(
                        _dataProtection.CreateProtector(ReasonProtectionPurpose)))
                    .HasMaxLength(4000);

                // Restrict request status to supported values (same style as Appointments).
                e.ToTable("AppointmentRequests", table =>
                {
                    table.HasCheckConstraint(
                        "CK_AppointmentRequests_Status",
                        "`Status` IN ('Pending', 'Confirmed', 'Declined', 'Cancelled')");
                });

                // Restrict: patients and facilities are deactivated, never deleted, and
                // deleting one must not silently wipe request history.
                e.HasOne(r => r.Patient)
                    .WithMany()
                    .HasForeignKey(r => r.PatientId)
                    .OnDelete(DeleteBehavior.Restrict);

                e.HasOne(r => r.Facility)
                    .WithMany()
                    .HasForeignKey(r => r.FacilityId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            // Task C1: follow-ups requested by a clinician after an attended appointment.
            builder.Entity<FollowUp>(e =>
            {
                e.Property(f => f.Status)
                    .HasMaxLength(20)
                    .IsRequired()
                    .HasDefaultValue(FollowUpStatuses.Open)
                    // Like AppointmentRequest.Status: two receptionists booking the same
                    // follow-up at once make the second save fail instead of overwriting.
                    .IsConcurrencyToken();

                // Encrypted at rest like AppointmentRequest.Reason, and sized the same way.
                // Null stays null (no note), so it is never encrypted.
                // (Cast: the converter is string -> string; EF never passes it a null.)
                e.Property(f => f.Note)
                    .HasConversion((Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter)new ProtectedTextConverter(
                        _dataProtection.CreateProtector(FollowUpNoteProtectionPurpose)))
                    .HasMaxLength(4000);

                e.ToTable("FollowUps", table =>
                {
                    table.HasCheckConstraint(
                        "CK_FollowUps_Status",
                        "`Status` IN ('Open', 'Booked', 'Closed')");
                });

                // At most one follow-up per attended appointment (unique index from WithOne).
                e.HasOne(f => f.Appointment)
                    .WithOne()
                    .HasForeignKey<FollowUp>(f => f.AppointmentId)
                    .OnDelete(DeleteBehavior.Restrict);
                e.HasIndex(f => f.AppointmentId).IsUnique();

                // Task C3: the appointment booked for it answers this follow-up only.
                // MySQL allows many NULLs in a unique index, so open follow-ups don't clash.
                e.HasOne(f => f.BookedAppointment)
                    .WithOne()
                    .HasForeignKey<FollowUp>(f => f.BookedAppointmentId)
                    .OnDelete(DeleteBehavior.Restrict);
                e.HasIndex(f => f.BookedAppointmentId).IsUnique();

                e.HasOne(f => f.CreatedByUser)
                    .WithMany()
                    .HasForeignKey(f => f.CreatedByUserId)
                    .OnDelete(DeleteBehavior.Restrict);
            });
        }
    }
}
