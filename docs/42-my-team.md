# 42. My team: the manager dashboard

**Added:** 30 November 2026 · **Roadmap:** docs/35 §2, "Manager dashboard" · **Code:** `Application/Employees/TeamService.cs`, `Web/Controllers/TeamController.cs`, `Web/Views/Team/Index.cshtml`

One page where a manager sees their people and what is waiting for them: *Employees → My team*.

## Who sees it

There is no permission to grant. GRSMS works out each person's team from the employee records:

| Who | Their team |
|---|---|
| **Head of Department** | Everyone in the departments they head (as on the employee list), plus anyone elsewhere whose line manager is them |
| **Line manager** | The employees whose line manager is them |

* **Direct reports** are the people whose line manager is you, or, when no line manager is set, whose department you head. This is the same rule the organisation chart and the employee list's *Manager* column use.
* You are never on your own team, and separated staff never appear.
* Someone who manages nobody sees no *My team* link, and opening `/Team` gives *access denied*.
* A Head of Department whose direct reports differ from the whole department gets two tabs: **Whole department** (the default) and **Direct reports**.

To change who reports to whom, use *Update job details* on the employee and set the line manager.

## What the page shows

1. **Figures:** team members, on probation, contracts ending within 90 days, and new starters on the way.
2. **Needs your attention:**
   * probation steps waiting for you (initial meeting, first and final assessment), with their due date;
   * contracts ending within 90 days;
   * induction tasks given to you.
3. **Coming up in the next 14 days:**
   * new starters in your departments, with their first day and onboarding stage;
   * your team's birthdays and work anniversaries. These follow the Celebrations settings, and people who opted out are left out.
4. **The team list:** photo, name, employee number, position, department, site, line manager, date joined and status. Under the status it adds *probation until …*, *contract ends …* (within 90 days) and *profile incomplete*.

## What it does not change

* **Nobody sees more than before.** A Head of Department already sees their department's staff, probations and new starters on other pages.
  * A name links to the employee record only when you may already open it.
  * A HOD's direct report in another department appears without a link or photo.
  * A line manager who is not a HOD sees their direct reports' work details only, without links. They are already emailed when those contracts are about to end.
* **No pay or other money figures** are shown.
* No database change. *My team* reads the existing employee, probation, onboarding and celebration records.

## Tests

* `TeamServiceTests`:
  * a HOD's department and direct reports, never themself or separated staff;
  * a HOD's direct report in another department is not openable;
  * a line manager's direct reports only, without links;
  * no team means no page.
* `EmployeeWebTests.A_head_of_department_opens_my_team_and_staff_without_a_team_cannot`: the menu link and the page for a HOD, and *access denied* for staff with no team.
