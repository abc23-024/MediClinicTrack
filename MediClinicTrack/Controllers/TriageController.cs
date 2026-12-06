using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using System.Security.Claims;

namespace MediClinicTrack.Controllers
{
    [Authorize(Roles = "Receptionist, Manager, Admin")]
    public class TriageController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly AuditService _auditService;

        public TriageController(ApplicationDbContext context, AuditService auditService)
        {
            _context = context;
            _auditService = auditService;
        }

        // Task 5.1: Triage list
        public async Task<IActionResult> Index()
        {
            // Get all pending requests, oldest first
            var pendingRequests = await _context.AppointmentRequests
                .Include(r => r.Patient)
                .Include(r => r.Facility)
                .Where(r => r.Status == AppointmentRequestStatuses.Pending)
                .OrderBy(r => r.CreatedAt)
                .ToListAsync();

            return View(pendingRequests);
        }

        // Task 5.2 & 5.3: Confirm booking and log to audit
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Confirm(int requestId, int practitionerId, DateTime startTime)
        {
            var request = await _context.AppointmentRequests.FindAsync(requestId);
            if (request == null) return NotFound();

            // 1. Create the Appointment
            var appointment = new Appointment
            {
                PatientId = request.PatientId,
                PractitionerId = practitionerId,
                StartTime = startTime,
                EndTime = startTime.AddMinutes(20), // Default 20 min slot
                Status = "Scheduled"
            };

            _context.Appointments.Add(appointment);

            // 2. Update the Request Status
            request.Status = AppointmentRequestStatuses.Booked;
            _context.AppointmentRequests.Update(request);

            await _context.SaveChangesAsync();

            // 3. Task 5.3: Log the Audit Entry
            var currentUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            
            // IMPORTANT: Check your AuditAction.cs to see the exact name! 
            
            await _auditService.RecordAsync(
                actorUserId: currentUserId!,
                action: AuditAction.AppointmentConfirmed, 
                targetUserId: null, 
                summary: $"Confirmed request {request.TrackingReference} for practitioner {practitionerId}"
            );

            return RedirectToAction(nameof(Index));
        }
    }
}