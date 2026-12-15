# Clinic workflow sprint backlog and acceptance criteria

The sprint closes the loop from a patient request to triage, attendance, follow-up booking and facility reporting. Use the task IDs below for traceability. Link the formal product backlog story IDs when they are assigned.

## US05 Appointment triage and changes

- **A1** A receptionist can decline a pending request with a reason from the configured list. The patient sees **Declined** and that reason in **My requests**. The action is audited.
- **A2** A patient can confirm cancellation of their own pending request. The request becomes **Cancelled** and the action is audited. Another patient's request and a handled request cannot be cancelled through this flow.
- **A3** A receptionist can cancel a confirmed appointment with a reason. The schedule shows the released slot as **Free**, the patient sees **Cancelled**, and the action is audited.
- **A4** A receptionist can move a confirmed appointment into a free slot. The new appointment and release of the original slot occur together. If the new slot is taken, the original booking stays in place. When two receptionists try to reschedule the same appointment, only one change succeeds.
- **A5** Demonstrate permissions and the rescheduling race with automated tests. Only receptionists can use the receptionist actions.

## Clinician day and outcomes

As a clinician, I can see my appointments and record attendance so the clinic knows what happened.

- **B1** A manager can link a clinician account to one practitioner. The same clinician account cannot be linked to a second practitioner.
- **B2** **My day** opens on the clinic's current date and allows a date change. It returns appointments for the signed-in clinician's linked practitioner only.
- **B3** From the appointment start time, the treating clinician can set **Attended** or **Did not attend** on their own scheduled appointment. The change is audited. Attempts on a future or another practitioner's appointment are refused.
- **B4** Include automated checks for ownership, the time boundary and the two outcomes.

## Follow-up booking

As a treating clinician, I can request a follow-up so reception can book the patient by the due date.

- **C1–C2** The treating clinician can create one follow-up for an attended appointment. It has a clinic due date of today or later, starts **Open**, and accepts up to 200 characters of optional non-clinical scheduling text. The note is encrypted and excluded from audit summaries. The request is audited.
- **C3** A receptionist can see open follow-ups, overdue first. Selecting a free slot books the same patient and changes the follow-up to **Booked** atomically. An unavailable slot leaves it open. A concurrent booking attempt cannot add a second booking or claim a taken slot.
- **C4** Stretch. A booked follow-up is listed under the patient's upcoming appointments with a **Follow-up** label.
- **C5** Verify treating-clinician access, overdue ordering, and slot and follow-up booking races.

## Manager information

As a manager, I can review aggregate information for one facility and clinic date range so I can see attendance and outstanding work.

- **D1** For both endpoints inclusive, count all statuses by appointment start date and report attended, did not attend and cancelled separately. The no-show rate is did not attend divided by the sum of both recorded attendance outcomes. An empty denominator produces no rate.
- **D1** Count currently pending requests by preferred date and measure the oldest matching wait from submission to now. Count currently open follow-ups by due date. An open item is overdue when its due date is before today's clinic date.
- **D2** The manager dashboard shows these counts with facility and date filters. Changing either filter changes the results. Empty results are clear, and reports show no patient-identifying detail or reason for visit.
- **D3** Stretch. A manager can open the list behind a tile. The lists exclude reasons for visit.
- **D4** Seeded expected totals match the report, and non-manager roles cannot open it.

## Remaining sprint work

| Backlog | Scope | Sprint decision |
| --- | --- | --- |
| E1–E5 | Confirmation transaction, patient as audit target, audit access to the full reason, shared key storage and backups, and ERD and data dictionary alignment | Must |
| F1–F4 | Usability and screen-reader checks, findings, synthetic demo data, end-to-end regression and defect report | Must |
| F5–F8 | Role guides and decision records, portfolio, Scrum activities and Product Owner review | Must |
| C4, D3, E6, E7 | Patient follow-up label, report drill-through, triage success-message cleanup and stale branch note | Stretch |
| Future or excluded | Practitioner leave and overlaps, clinical notes, SMS and email reminders, SignalR schedule push | Outside sprint scope |

## Sprint Review

| Work | Evidence available for review |
| --- | --- |
| A1–A2 | Decline and patient cancellation merged. [Decline PR](https://github.com/abc23-024/MediClinicTrack/pull/41) · [Patient cancellation PR](https://github.com/abc23-024/MediClinicTrack/pull/43) |
| B1–B3 | Clinician linking, daily view and outcomes merged. [Clinician PR](https://github.com/abc23-024/MediClinicTrack/pull/42) |
| C1–C3 | Follow-up migration, clinician requests and reception booking merged. [Follow-ups PR](https://github.com/abc23-024/MediClinicTrack/pull/45) |
| D1, E4, F5, F8 | Local implementations and documentation are available for peer review. |

At review, walk through the journey from request to management report with synthetic data. Confirm the applicable criteria, green checks and peer review, keyboard and screen-reader evidence, and updated guides and board. Record the outcome and evidence for each story and defer incomplete work to the backlog. The review decision is pending.
