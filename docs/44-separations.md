# 44. Separations: resignation, retirement, end of contract, dismissal, redundancy, death

**Added:** 1 December 2026 (Phase 33) · **Code:** `Domain/Employees/Separation.cs`, `Application/Employees/SeparationService.cs`, `Web/Controllers/SeparationsController.cs`, `Web/Views/Separations/`

A separation records that an employee is leaving GREL. It is approved like a movement. HR then works through an exit checklist, and the day after the last working day the employee is marked **Separated** and can no longer sign in. Find it under *Employees → Separations*, use **Record a separation** on an employee's record, or, as an employee, **Hand in my resignation** under *My profile*.

**Switched off until the Super Admin turns it on** (*System settings → Modules in use → Separations*). Until then nobody sees it.

## The six types

| Type | Notes |
|---|---|
| **Resignation** | Asks for the main reason for leaving (better offer, pay, career growth, relocation, studies, personal, health, working conditions, other). The reasons feed the resignation figures. |
| **Retirement** | Normal or early retirement. |
| **End of contract** | The last working day defaults to the contract's end date. |
| **Dismissal** | After the disciplinary procedure. The letter has no "thank you" paragraph. |
| **Redundancy** | |
| **Death** | Asks for the date of death, which is also the last day. No letter is sent. |

Each type also records the **notice date** (not in the future), the **last working day** (at most a year ahead), the **details** (for the approvers, never printed) and an optional **extra paragraph for the letter**. HR can also record whether GREL **would employ the person again**.

## How it is approved

```
Raised ─► 1. Head of Department ─► 2. HR Manager ─► 3. Managing Director ─► Approved: serving notice ─(day after last working day)─► Left GREL
                └──────────── reject (with a reason) ─► Rejected
```

| Raised by | Approved by |
|---|---|
| the employee (their own resignation) | Head of Department → HR Manager → Managing Director |
| the Head of the employee's department | HR Manager → Managing Director |
| HR: an HR Manager or HR Administrator | Managing Director only. The Head of Department is emailed for information. |

* Stage 1 is also skipped when the department has no Head, or when the employee *is* the Head.
* Each approver is emailed and sees the separation under *My tasks* on the Home page.
* **Nobody** decides a separation about themselves, one they recorded, or two stages of the same one.
* **One open separation per employee.**
* **Withdraw:** an employee can withdraw their own resignation until it is fully approved. After that, they must speak to HR.
* **Cancel:** whoever recorded it, or an HR Manager, can cancel it until the employee has left (a reason is required). The employee then stays employed.

## When it is approved

* The **letter** is filed in the personnel file under *Generated letters*, except for a death:
  * *Acceptance of resignation*
  * *Notice of retirement*
  * *Notice of end of contract*
  * *Termination of employment*
  * *Notice of redundancy*

  The employee is emailed and can read and print it from the separation page. It contains no money figures: "final entitlements will be settled in line with GREL's conditions of service".
* The **exit checklist** is created, and HR (HR Manager or HR Administrator) ticks each item, with an optional note:
  1. handover of work;
  2. company property returned;
  3. IT and building access closed;
  4. exit interview;
  5. final entitlements passed to payroll and finance;
  6. clearance certificate.
* **The day after the last working day** (straight away if it has already passed), the daily job:
  * marks the employee **Separated**, with *left on* = the last working day;
  * closes their job history line on that day (nothing is deleted);
  * **cancels any open movement**;
  * **switches off their account**, so they can no longer sign in and their sessions end within minutes.

  A **Super Admin account is never switched off automatically**: HR Managers are emailed to hand the role over and switch it off under *Users*.
* **Rehiring someone who left:** switch their account back on under *Users* first, so they can sign in and apply.

## Who sees what

| Permission | Given to | Allows |
|---|---|---|
| `separations.view` *Open separations* | HR Administrator, HR Manager, Managing Director | every separation in the departments they may see |
| `separations.raise` *Record separations* | HR Administrator, HR Manager, Head of Department | recording one (a Head only in their own departments) |
| `separations.approve.hr` | HR Manager | deciding stage 2 and cancelling |
| `separations.approve.md` | Managing Director | deciding stage 3 |

* Every employee can hand in **their own resignation** without any permission.
* A Head of Department sees their departments' separations.
* An employee sees their own resignation at once, and any other separation about them once it is fully approved, without the approvers' comments.

## Database

New tables **Separations**, **SeparationActions** (history, never edited) and **SeparationChecklistItems**, plus a **LeftOn** column on Employees (migration `20261201093032_Phase33_Separations`). Nothing existing changes.

## Tests

* `SeparationServiceTests`:
  * an employee resigns and it goes HOD → HR → MD; she leaves the day after her last day (Separated, job history closed, account off); HR ticks the checklist; the letter;
  * recorded by HR, it goes straight to the MD, and a future last day waits for the daily job;
  * who may record what: one open at a time, date and detail checks, reject, withdraw;
  * leaving cancels open movements; no letter for a death; nothing shows while the switch is off.
* `SeparationWebTests`: resigning from My profile, and HR recording a retirement from the employee record for the MD.
* `ModuleSwitchWebTests`: hidden and refused while switched off.
