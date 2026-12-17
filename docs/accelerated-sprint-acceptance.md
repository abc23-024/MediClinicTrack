# Product Owner acceptance for 17 December

## A1 Historical schedule

Reception selects a Botswana clinic date (UTC+2). Yesterday means appointments whose stored local start falls on that calendar day, including its midnight and excluding the following midnight. A chronological list of actions performed yesterday would answer a separate question. Lecturer confirmation of that additional scope is outstanding.

Use the appointment ID as the row identity. Preserve multiple appointments at the same time, cancellations, historical appointments for inactive practitioners and appointments outside current working hours. Show the facility, practitioner, time and outcome. Completed reads Attended, Missed reads Did not attend, and a past-start Scheduled appointment reads Awaiting outcome. Distinguish an original released by rescheduling where a reliable link identifies it. Never guess from matching names or times.

Reception can browse previous and next days, return to Today, and see an empty date. Apply existing role and facility access rules. Historical rows have no booking, cancellation or rescheduling action. Existing eligibility checks still apply on direct requests. Test today's past-start appointment separately from a future slot.

## B1 Reporting definitions

For the practitioner report, use inclusive Botswana clinic dates and the originating appointment's practitioner and facility. Group by practitioner ID. Include registered practitioners with zero activity and retain inactive practitioners' historical results. Managers can select a facility and optionally a practitioner within it.

| Metric | Counting rule |
| --- | --- |
| Patients assisted | Distinct patient IDs on Completed appointments per practitioner. Counts across practitioners are not additive. |
| Completed consultations | Every Completed appointment, including repeat visits. |
| Did not attend | Every Missed appointment. |
| Cancelled | Every Cancelled appointment. The stored status includes originals released during rescheduling. A separate breakdown requires a reliable reschedule indicator. |
| Awaiting outcome | Scheduled appointments whose start precedes the current clinic time. |
| No-show rate | Missed divided by Completed plus Missed, presented as a percentage to one decimal place when needed. A zero denominator displays N/A. |
| Follow-ups requested | Count follow-ups against their originating appointment in the selected period, regardless of due date or current booking status. Rebooking the same follow-up adds no request. |

The report exposes aggregate counts and practitioner names to Managers. Patient names, identifiers, reasons and notes are excluded from the output.

## C3 Cancellation business rule

When reception successfully cancels the appointment booked for a follow-up, reopen the follow-up and clear its booking reference in the same transaction. Preserve its originating appointment, due date, creator and note. If rescheduling wins a concurrent attempt, keep the follow-up Booked against the replacement. A failed transaction must leave the previous state intact.

## D7 Acceptance record

Baseline main revision: `e09d71d`. [Integrated build and MySQL checks](https://github.com/abc23-024/MediClinicTrack/actions/runs/49897061942).

| Item | Evidence and decision |
| --- | --- |
| C4 Reception booking | [#53](https://github.com/abc23-024/MediClinicTrack/pull/53) merged. The direct invalid POST and inactive-patient redisplay cases now assert one patient-targeted access event, and successful submission has no duplicate view event. |
| C6 Manager dashboard | [#55](https://github.com/abc23-024/MediClinicTrack/pull/55) merged. The fixed-clock tests include the oldest of 30 clinic dates and exclude the preceding day. Facility changes, narrowed ranges, role checks and empty results have HTTP coverage. |
| Historical schedule | [#61](https://github.com/abc23-024/MediClinicTrack/pull/61) and [#62](https://github.com/abc23-024/MediClinicTrack/pull/62) are under review. Verify stored rows, labels and read-only navigation together after UI integration. |
| Management reporting | Verify the catalogue, practitioner report and appointment outcomes report together on the integrated revision. |
| Booking lifecycle | Verify new practitioner creation, working hours, reception booking, clinician My Day, deactivation and history on the integrated build. [#63](https://github.com/abc23-024/MediClinicTrack/pull/63) still needs the linked follow-up race evidence. |

**Decision: hold integrated sprint acceptance.** The reviewed baseline does not yet contain the complete historical schedule, reports and follow-up correction. Record the integrated commit, test run and observed demo results before granting acceptance.
