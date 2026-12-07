# Plan: Fix Designation Validation Error on Employee Create

**Status**: Done

## Summary
The `/HR/Employees/Create` page always shows `The Designation field is required.` even when a `Designation / Role` is selected. The page only posts `JobRoleId`, while `EmployeeDto.Designation` carries `[Required]`. The page handler tries to clear that binding error with `ModelState.Remove(nameof(EmployeeInput.Designation))`, but `nameof(...)` resolves to `"Designation"`, not the real binding key `"EmployeeInput.Designation"` (same for `Department`). The stale error survives, so `ModelState.IsValid` is false. The custom errors added for the Department/Job Role dropdowns also use unprefixed keys, so they never bind to their inline validation spans. Fix the `ModelState` keys to the bound names (`EmployeeInput.*`), matching the convention used elsewhere in the repo (e.g. `ModelState.Remove("RecipeInput.Name")` in `Pages/Production/Recipes/Create.cshtml.cs`).

## Scope
- **In-Scope**:
  - Correct `ModelState.Remove` keys for `Department` and `Designation` in the create page handler.
  - Correct `ModelState.AddModelError` keys for `DepartmentId` and `JobRoleId` so their inline `asp-validation-for` spans render.
- **Out-of-Scope**:
  - Changing `EmployeeDto` validation attributes.
  - Changes to the Edit page, service layer, or database schema.
  - Re-designing the form markup.

## Implementation Steps

### Phase 1: Correct ModelState keys
1. Update `Manufacture.Web/Pages/HR/Employees/Create.cshtml.cs` → `OnPostAsync`.
   - Replace `ModelState.Remove(nameof(EmployeeInput.Department))` with a key that includes the binding prefix, e.g. `ModelState.Remove($"{nameof(EmployeeInput)}.{nameof(EmployeeInput.Department)}")`.
   - Replace `ModelState.Remove(nameof(EmployeeInput.Designation))` with `ModelState.Remove($"{nameof(EmployeeInput)}.{nameof(EmployeeInput.Designation)}")`.
   - Replace the two `ModelState.AddModelError(nameof(EmployeeInput.DepartmentId), ...)` / `nameof(EmployeeInput.JobRoleId)` calls with prefixed keys (`EmployeeInput.DepartmentId`, `EmployeeInput.JobRoleId`) so the matching `asp-validation-for` spans display them.
   - *Dependencies*: None.

2. Keep the existing name-resolution logic and comment intact (resolve selected names into `Department` / `Designation` before validating). This is what makes the removal safe: the service still receives consistent values if extra validation runs later.
   - *Dependencies*: Parallel with Step 1 (same edit block).

## Relevant Files & Symbols
- `Manufacture.Web/Pages/HR/Employees/Create.cshtml.cs`: `CreateModel.OnPostAsync`; keys used with `ModelState.Remove` and `ModelState.AddModelError`.
- `Manufacture.Web/Pages/HR/Employees/Create.cshtml`: existing `asp-validation-for="EmployeeInput.DepartmentId"`, `EmployeeInput.JobRoleId`, `EmployeeInput.StaffCode` spans (no markup changes required).
- `Manufacture.Library/Models/DTOs/UserAndEmployeeDtos.cs`: `EmployeeDto.Designation` / `Department` `[Required]` attributes (context only, unchanged).
- `Manufacture.Web/Pages/Production/Recipes/Create.cshtml.cs`: reference for the repo's prefixed `ModelState` key convention.
- `Manufacture.Web/Services/EmployeeService.cs`: `CreateAsync` resolves names from ids and persists `Designation` (unchanged).

## Verification Plan
1. **Automated**:
   - `dotnet build Manufacture.Web/Manufacture.Web.csproj -v q --nologo` → 0 errors.
   - `dotnet test Manufacture.Tests/Manufacture.Tests.csproj` if the test DB/fixtures are available.
2. **Manual**:
   - Open `/HR/Employees/Create`, fill all required fields, select a department and a job role, submit.
   - Confirm the page redirects to `/HR/Index` with the success toast and the new staff row shows the selected designation and the auto-generated `EMP-###` code.
   - Submit again with the Job Role left blank → confirm `Please select a job role.` appears both in the summary and under the select, and no save occurs.
   - Submit with a duplicate email → confirm the service error appears in the validation summary.

## Context & Decisions Log
- **2026-12-07**: User report: "in the `/HR/Employees/Create` page, i got this error `Please correct the following before saving:The Designation field is required.` but i already selected the a designation in the `Designation / Role` field."
- **2026-12-07**: User requested the issue be fixed, not just explained.
- **2026-12-07**: Execution complete. `dotnet build Manufacture.Web` passed (0 errors); `dotnet test Manufacture.Tests` passed (275/275). Manual browser flow not run (requires live SQL Server data).

## Key Decisions & Trade-offs
- **Fix ModelState keys vs. removing DTO `[Required]`**: fixing the keys is surgical and keeps existing validation semantics for other consumers (Edit page, services) untouched. Removing `[Required]` from `EmployeeDto.Designation` was rejected because it weakens validation shared across pages.
- **Prefix via `nameof` composition instead of string literals**: keeps the code resilient to property renames while still producing the exact binding key.
- **No form markup changes**: the summary and inline spans already exist; only the keys need correcting.
