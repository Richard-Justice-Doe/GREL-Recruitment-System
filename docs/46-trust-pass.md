# 46. Trust and verification pass

**Date:** 1 December 2026 · **Branch:** `feature/ats-and-super-admin`

**Why:** GRSMS will be used by about 500 people. Before more features are added, this pass checks that what is built can be trusted: the right people see and do the right things, nothing gets stuck, and the data stays correct.

**Scope, newest code first.** Movements, Separations, Leave, My team, Background checks and "Move stages on automatically" were all built after the [security assessment](41-security-assessment.md) of 22 November. They were reviewed in full. The older modules were checked only where the new ones touch them: hiring, the scheduled jobs and the sidebar counts.

**Method:** source review of every service rule and scheduled job. Each bug fixed has a test; the full suite passes.

---

## 1. Fixed

| # | Severity | Finding | Fix |
|---|---|---|---|
| T1 | High | **Approvals waited for nobody.** A leave request waiting for a line manager, or a movement or separation waiting for a Head of Department, stayed there for ever when that person's account was switched off on the Users page. This was handled only when they left through a recorded separation. The daily reminder kept going to the inactive account. | Every run of the hourly job, anything waiting for an approver whose account is no longer active moves on to HR. The history line reads "GRSMS", and HR is told. *(LeaveService, MovementService, SeparationService: `MoveOn…Async`)* |
| T2 | High | **A job-history line could be added again every hour.** The hourly job loaded all the movements due before working through them. If one save clashed with someone editing at the same moment, the records after it were lost from view. The employee's new job was then saved but the movement stayed "Approved", so the next run added the same line again, and again every hour after that. Separations had the same pattern. | Each movement and separation is loaded again inside the loop, as the automatic-stage jobs already do. |
| T3 | Medium | **Background checks could not be finished after acceptance.** Since 1 December an offer may go out while checks are pending. Once the candidate accepted, the hiring case hid the buttons for recording outcomes, so pending checks stayed pending. | The outcome of a pending check can be recorded after acceptance. New checks are still added only before the offer is answered. |
| T4 | Low | **Emails at night.** "Leave starts tomorrow", the approver chasers and "acting appointment ending" were sent on the first hourly run after midnight. | They wait for the morning hour (`Reminders:FromHourGmt`, default 07:00), like every other reminder. Putting movements into effect, completing separations and moving work on to HR still run every hour. |

### Part 2 (older recruitment flows)

| # | Severity | Finding | Fix |
|---|---|---|---|
| T5 | Medium | **A Head who leaves is still named on their department.** A separation switches off the Head's account, but the department still names them as its Head. The Head of Department steps of recruitment, shortlisting, interviews, hiring and probation in that department then wait, and nobody is told. (The Users page already refuses to switch off a Head's account until a new Head is named; a separation did not go through that check.) | When the separation completes, the HR Managers are emailed: "Name a new Head of Department", naming the departments. The Departments list shows an **Account off** badge next to any Head whose account can no longer sign in. |
| T6 | Medium | **People who had left still received workflow emails.** Emails to a role already skipped switched-off accounts, but emails to a named person did not, for example a chaser to an approver, or "vacancy published" to a Head of Department. Someone who had left could keep receiving candidate and employee details. | Emails to a named person now go only to active accounts. Where one is still named on a record (for example, as an onboarding's first-day contact), it no longer appears on the new employee's letter either. |

## 2. Checked and sound

* **Access.** Every action of Leave, Movements and Separations is checked in the service, not only by hiding buttons. Each checks who you are, your stage and your department. Opening another person's request by changing the number in the address bar returns "not found". Leave setup changes are limited to the HR Manager.
* **Module switches.** Each switch blocks the pages on the server, not only the menu links. Background checks off blocks adding and completing checks.
* **Two people acting at once.** Every status change gives the record a new version. Of two people approving the same request at the same moment, one succeeds and the other is asked to reload: no double approvals, no double emails.
* **Four-eyes rules.** Nobody decides their own leave, movement or separation, one they raised, or two stages of the same one.
* **People who leave.** A completed separation cancels their open movements and leave after the last day, moves what waits for them on to HR, and switches off their account.
* **Older flows when someone is gone.** Recruitment requests, shortlisting, interview validation, hiring and probation find their Head of Department from the department, not from a name stored on the record, so naming a new Head fixes them at once. Recruiter work is open to every Recruitment Officer. An interview panel member who never hands in a scorecard can be recorded as absent, after which the scores can be validated. HR can complete or reassign any onboarding task.
* **Load.** The sidebar numbers are kept for 30 seconds per user, so they are not recounted on every page. HR's leave balance page works in a few queries for 500+ staff. GRSMS runs as one server, so the scheduled jobs run once.

## 3. Process rules decided by GREL (2 Dec 2026), now built

1. **A background check that fails once the offer has gone out (sent or accepted)** is emailed to the HR Managers and the Head(s) of Department, with the check, the notes and a link to the hiring case. Nothing is stopped automatically: they decide what follows, for example withdrawing the offer or stopping the onboarding. *(HiringService.CompleteCheckAsync)*
2. **A waiting leave request follows the employee's current approver.** Each hour, a request waiting at stage 1 moves to whoever would approve a new request: the current line manager, otherwise the Head of Department, otherwise HR. This covers a new line manager, a transfer, a new Head, and an approver whose account is switched off or who left. The new approver is emailed and the history shows "GRSMS". *(LeaveService.RefreshManagersAsync)*
3. **Annual leave days are pro rata when the grade changes during the year.** It applies to every type with days by grade. The days count by calendar days at each grade, rounded to the nearest half day: from 20 to 26 days on 1 July gives 23 days. A balance already open is adjusted when the movement takes effect or HR changes the job details, and the balance shows a note. A balance opened later is worked out from the job history. Someone who joins during the year still gets the full year's days, as before. *(LeaveEntitlements, LeaveWorkflow.ProRata)*
4. **Head of Department rights come only from being named Head of a department** (Administration → Departments). A user's home department no longer makes them its Head, so a Head who is replaced loses Head rights over that department at once. **Before go-live, check that every Head is named on their department.** A department showing "Not assigned" has nobody to do its Head of Department steps. *(AccessScope.HodDepartmentIdsAsync)*

## 4. Still to check

* **Slow pages under realistic data.** The code was read for slow patterns: lists that load everything and then filter, and one query per row. At GREL's size (about 500 staff and a few thousand applications a year) none of them is a problem: separations and leave requests are small tables, and the reports filter in the database. A real timing test needs a copy of production-sized data. GRSMS already logs any query slower than the threshold (`SlowQueryInterceptor`), so watch that log during the first weeks of use.
