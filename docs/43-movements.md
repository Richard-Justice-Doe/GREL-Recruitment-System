# 43. Movements: promotions, transfers, acting appointments, renewals and demotions

**Added:** 30 November 2026 (Phase 31) · **Roadmap:** item 4 of the 30 November order · **Code:** `Domain/Employees/Movement.cs`, `Application/Employees/MovementService.cs`, `Web/Controllers/MovementsController.cs`, `Web/Views/Movements/`

A movement changes an employee's job: their position, grade, department, site, line manager or contract. It is raised, approved in three stages, and then put into effect on its date. The job history gets a new line; nothing is edited. Find it under *Employees → Movements*, or use **Raise movement** on an employee's record.

**Switched off until the Super Admin turns it on** (*System settings → Modules in use → Movements*). Until then nobody sees it.

**No salary or other money figure is recorded.** The letter says remuneration follows GREL's conditions of service.

## The five types

| Type | What it may change | What it must change |
|---|---|---|
| **Promotion** | position, grade, line manager | the position or the grade |
| **Demotion** | position, grade, line manager | the position or the grade |
| **Transfer** | department, site, line manager, position | the department or the site |
| **Acting appointment** | position, grade, line manager, for a set period | the position |
| **Contract renewal** | contract end date, employment type | the contract end date |

The raise form starts with the employee's current job, so only the parts that change need typing. It also asks for an **effective date** (at most a year ahead), a **reason**, and an optional **note for the letter**. An acting appointment also needs an **end date** and lasts at most 12 months.

## How it is approved

```
Raised ─► 1. Head of Department ─► 2. HR Manager ─► 3. Managing Director ─► Approved ─(effective date)─► In effect
                └──────────── reject (with a reason) ─► Rejected                  acting: ─(day after end date)─► Ended
```

* **Whoever raises it skips their own stage and the ones before it:**

  | Raised by | Approved by |
  |---|---|
  | the Head of the employee's department | HR Manager → Managing Director |
  | HR: an HR Manager or HR Administrator | Managing Director only. The Head of Department is emailed for information and can still open it. |
  | anyone else (e.g. a custom role given *Raise movements*) | Head of Department → HR Manager → Managing Director |

* **Stage 1** is also skipped when the department has no Head, or when the employee *is* the Head.
* Each approver is emailed and sees the movement under *My tasks* on the Home page.
* **Reject** needs a reason. **Cancel** is open to whoever raised the movement, or an HR Manager, until it takes effect, and also needs a reason.
* **Nobody** raises or decides a movement about themselves, decides one they raised, or decides two stages of the same movement.
* **One open movement per employee.** A new one can be raised only once the last is finished. An acting appointment in effect counts as open until it ends.

## When it is approved

* The **letter** (*Letter of promotion MOV-2026-0001*, and so on) is filed in the employee's personnel file under *Generated letters*. It can be read and printed from the movement.
* The employee, whoever raised the movement, the Head of Department and the HR Managers are emailed.
* **On the effective date** the daily job writes the change to the employee and adds a line to the job history. If the date has already passed, this happens straight away. Only the parts the movement changes are written, so an update HR made in between is not undone.
* **Acting appointments:** HR and the Head of Department are reminded **14 days** before the end date. The day after, the previous job comes back (except parts HR has changed since), and the movement becomes **Ended**.

## Who sees what

| Permission | Given to | Allows |
|---|---|---|
| `movements.view` *Open movements* | HR Administrator, HR Manager, Managing Director | every movement in the departments they may see |
| `movements.raise` *Raise movements* | HR Administrator, HR Manager, Head of Department | raising one (a Head of Department only in their own departments) |
| `movements.approve.hr` | HR Manager | deciding stage 2 |
| `movements.approve.md` | Managing Director | deciding stage 3 |

* A Head of Department sees their own departments' movements without `movements.view`, including both sides of a transfer.
* Whoever raised or decides a movement can open it.
* Employees see their own movements once fully approved, together with the letter.

The permissions can be changed under *Administration → Roles*.

## Database

New tables **EmployeeMovements** and **EmployeeMovementActions** (history lines, never edited), from migration `20261130144104_Phase31_EmployeeMovements`. Nothing existing changes.

## Tests

* `MovementServiceTests`:
  * a promotion raised by the Head goes to HR, then the MD, and changes the job history on its date;
  * who may raise a movement, and what each type must change;
  * nobody approves what they raised, or two stages of the same movement;
  * a future transfer waits for its date, then the daily job puts it into effect;
  * an acting appointment is reminded once, then undone the day after it ends;
  * rejecting or cancelling needs a reason and frees the employee for a new movement.
* `MovementWebTests`: HR raises a promotion from the employee record; others cannot.
