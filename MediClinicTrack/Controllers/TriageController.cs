using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MediClinicTrack.Data;
using MediClinicTrack.Models;
using MediClinicTrack.Services;
using System.Security.Claims;

namespace MediClinicTrack.Controllers
{
    [Authorize(Roles = "Receptionist")]
    public class TriageController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly AuditService _auditService;
        private readonly BookingService _bookingService;

        public TriageController(ApplicationDbContext context, AuditService auditService, BookingService bookingService)
        {
            _context = context;
            _auditService = auditService;
            _bookingService = bookingService;
        }

        public async Task<IActionResult> Index()
        {
            var pendingRequests = await _context.AppointmentRequests
                .Include(r => r.Patient)
                .Include(r => r.Facility)
                .Where(r => r.Status == AppointmentRequestStatuses.Pending)
                .OrderBy(r => r.CreatedAt)
                .ToListAsync();

            return View(pendingRequests);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Confirm(int requestId, int practitionerId, DateTime startTime)
        {
            var request = await _context.AppointmentRequests.FindAsync(requestId);
            if (request == null) return NotFound();

            var bookingRequest = new BookingRequest
            {
                PatientId = request.PatientId,
                PractitionerId = practitionerId,
                FacilityId = request.FacilityId,
                StartTime = startTime
            };

            var result = await _bookingService.BookAppointmentAsync(bookingRequest);

            if (!result.Success)
            {
                TempData["ErrorMessage"] = result.Message;
                return RedirectToAction(nameof(Index));
            }

            request.Status = AppointmentRequestStatuses.Booked;
            _context.AppointmentRequests.Update(request);
            await _context.SaveChangesAsync();

            var currentUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            await _auditService.RecordAsync(
                actorUserId: currentUserId!,
                action: AuditAction.AppointmentConfirmed,
                targetUserId: null,
                summary: $"Confirmed request {request.TrackingReference} into appointment {result.AppointmentId}"
            );

            TempData["SuccessMessage"] = "Appointment successfully booked!";
            return RedirectToAction(nameof(Index));
        }
    }
}
