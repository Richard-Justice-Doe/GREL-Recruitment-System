# 45. Leave: requests, approvals, balances, calendar

**Added:** 1 December 2026 (Phase 30, designed in [30](30-hr-platform-impact-analysis.md) §5.3) · **Code:** `Domain/Leave/Leave.cs`, `Application/Leave/LeaveService.cs`, `Application/Leave/LeaveSetupService.cs`, `Web/Controllers/LeaveController.cs`, `Web/Controllers/LeaveSetupController.cs`, `Web/Views/Leave/`, `Web/Views/LeaveSetup/`

Employees apply for leave. Their line manager approves, then HR. Balances are kept per year, and managers see who is away.

**Switched off until the Super Admin turns it on** (*System settings → Modules in use → Leave*). Until then nobody sees it.

## Before staff start: Leave setup (HR Manager)

*Leave → Leave setup*:

1. **Leave types.** GRSMS starts with eight. **Check each one against GREL's leave policy before switching Leave on**; the days below are starting values only.

   | Type | Starts with | Balance | Paid | Carry max | Document |
   |---|---|---|---|---|---|
   | Annual leave | 15 days, **or the grade's days** | yes | yes | 5 | |
   | Casual leave | 5 | yes | yes | 0 | |
   | Sick leave | no limit | no | yes | | more than 2 days |
   | Maternity leave | 60 working days (12 weeks) | yes | yes | 0 | always |
   | Paternity leave | 5 | yes | yes | 0 | |
   | Compassionate leave | 5 | yes | yes | 0 | |
   | Study leave | no limit | no | yes | | always |
   | Unpaid leave | no limit | no | **no** | | |

   * *Balance*: the type is limited to its days per year, plus any days carried forward.
   * *No limit*: the approvers judge each request.
   * *Document*: a supporting document (PDF or photo) is required above that number of days.
   * Types can be added or switched off.
2. **Annual leave days per grade** (GREL's choice: annual leave by grade). Grades left empty, and staff with no grade, get the type's 15 days.
3. **Public holidays** for each year. They are never counted as leave days.

Days are always **working days: Monday to Friday, public holidays not counted.**

## Applying (every employee)

*My leave* (menu) shows:
* what is left of each type for the year;
* days taken and days waiting for approval;
* the employee's requests.

**Apply for leave** asks for:
* the type;
* the first and last day (the page counts the working days);
* optionally, who covers the work, a reason and a document.

A request is refused when:
* it is longer than what is left;
* it overlaps another request;
* it covers only weekends or holidays;
* it crosses 31 December (make two requests);
* it starts more than 7 days ago (for older leave, ask HR);
* it needs a document and none is attached.

The employee can **cancel** until the leave starts; the days go back to the balance.

## Approving

```
Applied ─► 1. Line manager ─► 2. HR ─► Approved
               └── not approved (with a reason) ─► Rejected
```

* **Stage 1** is the employee's **line manager** or, when none is set, the **Head of their department**. It is skipped when there is neither, or when the employee is the Head.
* **A waiting request follows the employee's current approver** (2 Dec 2026, [46](46-trust-pass.md)). If the employee gets a new line manager or Head while stage 1 waits, or the approver's account is switched off, the request moves within the hour to the person who would approve a new request. If there is nobody, it moves on to HR. The history shows each move as "GRSMS".
* **Stage 2** is HR: anyone with *Manage leave* (HR Administrators and HR Managers).
* Nobody approves their own leave, or both stages of the same request.
* Approvers see a request under *My tasks* and on the **Leave** page (*Waiting for me*). The request page warns when colleagues in the same department, or the person named to cover, are away at the same time.
* **Emails:**
  * the next approver when a request needs them;
  * the employee when it is approved (with the day they are back) or not approved;
  * the person covering;
  * the employee and line manager the day before the leave starts;
  * an approver who has left a request **3 days**, once per stage.

## HR

* **Record leave** for an employee (e.g. sick leave reported by phone). It is approved at once, and the line manager is told.
* **Recall** someone from leave that is running. They are back at work on the chosen day, and the days not taken go back to the balance.
* **Balances:** everyone's balance of a type for a year, with **Download CSV**.
  * **Adjust** adds or takes away days, with a reason, e.g. opening balances for staff hired before GRSMS. Adjustments are shown with who made them and when.
  * Balance rows open when first needed: the entitlement (grade or type), plus up to the type's carry-forward limit of what was left the year before. **Nothing carries over from years before GRSMS**; enter those as adjustments.
  * **A grade change during the year counts pro rata** (2 Dec 2026, [46](46-trust-pass.md)). It applies to annual leave, or any type with days by grade. The days before the change count at the old grade and the rest of the year at the new one, by calendar days, rounded to the nearest half day. Example: from 20 to 26 days on 1 July gives 23 days that year. A balance already open is adjusted when the movement takes effect or HR changes the job details, and the balance shows a note. Someone who joins during the year still gets the full year's days.
* **Who's away:** a month view of approved and waiting leave, by department. Line managers and Heads of Department see their own people.

## Payroll

Unpaid leave is recorded, so payroll can count the working days of unpaid leave in each month (`LeaveService.UnpaidDaysAsync`).

## Permissions

| Permission | Given to | Allows |
|---|---|---|
| `leave.manage` *Manage leave (HR)* | HR Administrator, HR Manager | every request and balance, the HR stage, recording, adjusting, recall |
| `leave.setup` *Set up leave* | HR Manager | leave types, days per grade, public holidays |

Applying needs no permission. Line managers and Heads of Department approve by the reporting line.

## Not in this version

* **Half days.**
* **Leave limited by gender** (GRSMS does not hold the employee's own gender; HR checks maternity and paternity leave when approving).
* **Pro-rating annual leave** for people who join during the year (HR adjusts).
* **A "who's away" box on *My team*** (the calendar page covers it).

## Database

New tables `LeaveTypes` (with the eight types), `LeaveGradeEntitlements`, `PublicHolidays`, `LeaveBalances`, `LeaveRequests` and `LeaveRequestActions` (migration `Phase30_Leave`). Nothing existing changes.

## Tests

* `LeaveServiceTests`:
  * line manager then HR; working days skip the weekend and a holiday; booked days count;
  * the checks on a request (balance, year, weekends, document, too far back, overlap, cancel);
  * carry-forward capped, and HR adjustments;
  * HR records leave approved at once, recalls running leave; nothing works while Leave is off.
* `LeaveWebTests`: apply, the line manager approves, HR's balances and CSV, the calendar and Leave setup.
* `ModuleSwitchWebTests`: the leave pages refused while switched off.
