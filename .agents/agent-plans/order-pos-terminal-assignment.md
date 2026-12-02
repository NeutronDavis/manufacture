# Plan: Assign Orders to POS Terminals

**Status**: Done (build + full test suite verified; manual UI walkthrough pending)
**Created**: 2026-12-01
**Implemented**: 2026-12-01
**Requested By**: User
**Areas**: `/Sales/Orders/Details` (admin and sales-rep assignment flows)

## Summary

Customer pre-orders are created with no sales rep, POS terminal, or product repository. The Details page must let an admin pick an active POS terminal (shown with the employee/sales rep assigned to it) and have that selection write the full assignment onto the order:

`SalesRepId`, `SalesRepName`, `PosTerminalId`, `PosTerminalCode`, `ProductRepositoryId`.

Sales reps keep the existing **Accept order** button; accepting resolves the terminal assigned to that rep's employee and writes the same five fields. Because receipt deduction already reads `order.ProductRepositoryId` first, this makes "Complete Sale & Deduct" deduct from the repository linked to the selected terminal.

Resolution direction is fixed by the user: use `PosTerminal.AssignedEmployeeId` → employee name → active `SalesRep` whose `EmployeeId` matches.

## Scope

- **In-Scope**:
  - Admin POS-terminal selector on `/Sales/Orders/Details` for any open order (assign or correct an existing assignment), with current terminal preselected.
  - All active terminals listed; options without an active sales rep or without a product repository are disabled with a reason.
  - Sales-rep Accept flow resolves their assigned terminal and writes the five order fields.
  - Shared service assignment logic; domain `Order.PosTerminalId` exposure for preselect.
- **Out-of-Scope**:
  - Changing terminal/rep assignment on closed/completed orders.
  - Changing customer pre-order creation, receipt deduction logic, stock ledger behavior, or terminal CRUD screens.
  - Adding new database columns or migrations (`Orders` already has all five columns; `PosTerminals` already has `AssignedEmployeeId`/`ProductRepositoryId`).
  - Sales rep reassignment after acceptance (Accept remains available only while unassigned; admins can correct via the selector).
  - Resolving terminals via `SalesRep.PosTerminalId` as the primary path; `AssignedEmployeeId` is the drill-down per the user.

## Implementation Steps

### Phase 1: Service Assignment Logic

1. **Expose the order's terminal ID on the domain model** in `Manufacture.Library/Models/Domain/SalesEntities.cs` and `Manufacture.Web/Services/SalesService.cs`.
   - Add `public int? PosTerminalId { get; set; }` to the domain `Order` class (the entity already has it).
   - Map it in `SalesService.MapOrder`: `PosTerminalId = order.PosTerminalId`.
   - This is used to preselect the admin selector and avoids fragile code-only matching.
   - *Dependencies*: None.

2. **Replace the assignment contract** in `Manufacture.Library/Interfaces/ISalesService.cs`.
   - Remove `AssignOrderSalesRepAsync`.
   - Add:
     - `Task<bool> AssignOrderToTerminalAsync(int orderId, int terminalId, CancellationToken cancellationToken = default);`
     - `Task<bool> AcceptOrderForSalesRepAsync(int orderId, int salesRepId, CancellationToken cancellationToken = default);`
   - Both return `false` only for not-found/closed/already-assigned states; configuration problems throw `InvalidOperationException` with user-facing messages.
   - *Dependencies*: None.

3. **Implement the two methods in `Manufacture.Web/Services/SalesService.cs`**, replacing `AssignOrderSalesRepAsync`.
   - Shared helper:
     - `ApplyTerminalAssignment(OrderEntity order, SalesRepEntity rep, PosTerminalEntity terminal)` sets all five fields plus `UpdatedAt`.
     - Validate the terminal has `ProductRepositoryId`; optionally load `Include(t => t.ProductRepository)` and reject an inactive repository with a clear message.
   - `AssignOrderToTerminalAsync(orderId, terminalId)`:
     - Load the order; return `false` if missing or closed (Completed/Dispatched/Cancelled).
     - Load the terminal with `AssignedEmployee` and `ProductRepository`, active only. Throw if not found/inactive.
     - Throw if `terminal.AssignedEmployeeId` is null ("POS … has no employee assigned.").
     - Resolve the active sales rep: `_db.SalesReps.FirstOrDefault(r => r.EmployeeId == terminal.AssignedEmployeeId && r.IsActive)`; throw if none.
     - Throw if `terminal.ProductRepositoryId` is null or its repository is inactive.
     - Apply the assignment and `SaveChangesAsync`. Reassignment of an already-assigned open order is allowed.
   - `AcceptOrderForSalesRepAsync(orderId, salesRepId)`:
     - Load the order; return `false` if missing, closed, or already has `SalesRepId` (stale Accept click).
     - Load the active sales rep; throw if missing.
     - Find active terminals with `AssignedEmployeeId == rep.EmployeeId` (include `ProductRepository`).
     - If none, throw "No POS terminal is assigned to you. Ask an administrator to assign one."
     - If one, use it. If several, prefer the terminal matching `rep.PosTerminalId`, otherwise the lowest `TerminalCode` (deterministic fallback).
     - Apply the assignment and save.
   - Per the user's instruction, acceptance writes **all five fields**, even if the order already carried a terminal; Accept is only offered while the order is unassigned.
   - *Dependencies*: Depends on Step 2.

### Phase 2: Details Page Model

4. **Update `Manufacture.Web/Pages/Sales/Orders/Details.cshtml.cs`**.
   - Replace `List<SalesRepProfile> SalesReps` with `List<PosTerminal> Terminals`.
   - Replace `int? SelectedSalesRepId` with `int? SelectedTerminalId`.
   - Add `HashSet<int> ActiveSalesRepEmployeeIds` for the view's disabled-state calculation.
   - Replace `CanAssignRep` with `CanAssignTerminal => IsSuperAdmin && IsOrderOpen` (per user choice: any open order).
   - `OnGetAsync` for SuperAdmin:
     - `Terminals = await _salesService.GetTerminalsAsync(cancellationToken: ct);` (active only).
     - Load active sales reps and collect their non-null `EmployeeId` values into `ActiveSalesRepEmployeeIds`.
     - `SelectedTerminalId = order.PosTerminalId ?? Terminals.FirstOrDefault(t => t.TerminalCode == order.PosTerminalCode)?.Id;`
   - Replace `OnPostAssignRepAsync` with `OnPostAssignTerminalAsync(int id, int? selectedTerminalId, ...)`:
     - Keep the SuperAdmin guard, open-order guard, and selected-value guard.
     - Call `AssignOrderToTerminalAsync(id, selectedTerminalId.Value, ct)`.
     - Success message names the terminal; catch `InvalidOperationException` into `TempData["ErrorMessage"]`.
   - Update `OnPostAcceptOrderAsync`:
     - Keep the SalesRep guard and current-rep lookup.
     - Call `AcceptOrderForSalesRepAsync(id, currentRep.Id, ct)` instead of `AssignOrderSalesRepAsync`.
     - Wrap in `try/catch (InvalidOperationException)` and surface the message (currently uncaught).
     - Success message can include the resulting terminal code from the refreshed order or a generic "accepted and assigned".
   - *Dependencies*: Depends on Steps 1–3.

### Phase 3: Details Page UI

5. **Rework the Sales Rep Assignment card** in `Manufacture.Web/Pages/Sales/Orders/Details.cshtml`.
   - Keep the sales-rep branch unchanged: `@if (Model.CanAcceptOrder)` shows the **Accept order** button.
   - Replace the admin `else if (Model.CanAssignRep)` form with `else if (Model.CanAssignTerminal)`:
     - Select name `selectedTerminalId`, labelled "POS Terminal / Sales Rep".
     - Loop `Model.Terminals`; option text: `POS-01 · Main Counter — Babatunde Alabi` (fall back to "Unassigned" when `AssignedEmployeeName` is blank).
     - Compute per option:
       - `hasRep = terminal.AssignedEmployeeId.HasValue && Model.ActiveSalesRepEmployeeIds.Contains(terminal.AssignedEmployeeId.Value)`
       - `hasRepo = terminal.ProductRepositoryId.HasValue`
       - Disable when `!hasRep || !hasRepo`, appending a reason such as `(no active sales rep)` or `(no product repository)`.
     - Preselect `Model.SelectedTerminalId`.
     - Submit button "Save Assignment" to handler `AssignTerminal`.
     - If the order's current terminal is not in the active list, show a small note with the current `PosTerminalCode` so the admin knows why nothing is preselected.
   - Keep the read-only assigned-rep block for closed orders / non-admin roles.
   - The existing order summary already displays **POS Terminal**; it will reflect the new code after the redirect.
   - *Dependencies*: Depends on Step 4.

### Phase 4: Verification

6. **Confirm receipt deduction needs no change** in `Manufacture.Web/Services/SalesService.cs` (`DeductAndCompleteOrderAsync`).
   - It already prefers `order.ProductRepositoryId` then `order.PosTerminal?.ProductRepositoryId`; assigning `ProductRepositoryId` on selection is sufficient.
   - No change to `Receipt.cshtml.cs` or the stock ledger.
   - *Dependencies*: None (verification only).

## Relevant Files & Symbols

- `Manufacture.Library/Models/Domain/SalesEntities.cs`: `Order` domain — add `PosTerminalId`.
- `Manufacture.Web/Services/SalesService.cs`:
  - `AssignOrderSalesRepAsync` (replace).
  - `MapOrder` (map `PosTerminalId`).
  - `MapTerminal` / `GetTerminalsAsync` (existing terminal + assigned employee data).
  - `DeductAndCompleteOrderAsync` (reference only — already uses `ProductRepositoryId`).
- `Manufacture.Library/Interfaces/ISalesService.cs`: replace the assignment method with the two new methods.
- `Manufacture.Web/Pages/Sales/Orders/Details.cshtml.cs`: properties, `CanAssignTerminal`, `OnGetAsync`, `OnPostAssignTerminalAsync`, `OnPostAcceptOrderAsync`.
- `Manufacture.Web/Pages/Sales/Orders/Details.cshtml`: Sales Rep Assignment card.
- `Manufacture.Library/Models/Entities/SalesRep.cs`: `EmployeeId` and `PosTerminalId` used for resolution/tie-break.
- `Manufacture.Library/Models/Entities/PosTerminal.cs`: `AssignedEmployeeId`, `ProductRepositoryId`, `IsActive`.
- `Manufacture.Library/Models/Entities/Order.cs`: reference only — columns already exist.

## Verification Plan

1. **Automated**:
   - `dotnet build Manufacture.slnx`
   - `dotnet test Manufacture.Tests/Manufacture.Tests.csproj`
   - If the running app locks `bin\Debug`, build/test with `-o %TEMP%\opencode\...` and a `Manufacture.slnx` marker beside the output (needed by `RbacSeedScriptTests`).
2. **Admin assignment — customer pre-order**:
   - Create a pre-order as a Customer; confirm the order has no sales rep or POS terminal.
   - As SuperAdmin open `/Sales/Orders/Details/{id}`; confirm the POS selector lists active terminals with assigned employee names, and invalid ones are disabled with reasons.
   - Select a terminal and save; confirm the order now shows the terminal and the database fields `SalesRepId`, `SalesRepName`, `PosTerminalId`, `PosTerminalCode`, `ProductRepositoryId` match the terminal/rep.
   - Print/complete the sale; confirm stock is deducted from that terminal's repository and movement rows reference the order.
3. **Admin reassignment**:
   - Reopen the same open order, choose a different terminal, save; confirm all five fields and the displayed terminal change, and the next deduction uses the new repository.
4. **Sales rep acceptance**:
   - As a SalesRep with an assigned terminal, open an unassigned order; confirm **Accept order** is shown.
   - Accept; confirm all five fields are written from the rep's terminal and printing deducts from its repository.
   - As a rep with no assigned terminal, attempt Accept; confirm a clear error and that the order stays unassigned.
5. **Regression**:
   - Closed/completed orders show the read-only assignment block and cannot be reassigned.
   - Non-admin staff do not see the terminal selector.
   - Staff-created orders continue to save and print normally.

## Context & Decisions Log

- **2026-12-01**: "for get about the first request" — the earlier rep-terminal fallback design is superseded.
- **2026-12-01**: "at the `/Orders/Details` page for the admin, ill like the admin to see list of POS(name of the sales rep employee asign to it). this will help solve the problem such that when the admin user select one it will do two thing, update the Order table with the `SalesRepId,SalesRepName,PosTerminalId,PosTerminalCode,ProductRepositoryId`"
- **2026-12-01**: "note we will be using the `AssignedEmployeeId` to drill down and get the employee sales reb name"
- **2026-12-01**: "but for a sales rep, the seles rep should keep seeing the Accept order button, when cliked, it should get the terminal where that sales rep is assigned to an update the order `SalesRepId,SalesRepName,PosTerminalId,PosTerminalCode,ProductRepositoryId`"
- **2026-12-01** (user choice): Admin selector appears for **any open order** and may correct an existing assignment.
- **2026-12-01** (user choice): Show **all active terminals**; disable those without an active sales rep or without a product repository, with a reason.

## Execution Notes

- **2026-12-01**: Steps 1–6 implemented as planned.
  - Domain `Order.PosTerminalId` added and mapped from the entity.
  - `ISalesService` now exposes `AssignOrderToTerminalAsync` and `AcceptOrderForSalesRepAsync`; `AssignOrderSalesRepAsync` removed.
  - `SalesService` resolves the rep from `PosTerminal.AssignedEmployeeId`, validates an active terminal + repository, and writes `SalesRepId`, `SalesRepName`, `PosTerminalId`, `PosTerminalCode`, `ProductRepositoryId`.
  - Admin Details page lists all active terminals with the assigned employee name; options without an active rep or repository are disabled with a reason; current terminal is preselected and reassignment is allowed on open orders.
  - Sales rep Accept now resolves the rep's terminal by `AssignedEmployeeId` and surfaces configuration errors instead of throwing.
  - Receipt deduction was confirmed unchanged; it already uses `order.ProductRepositoryId`.
- **Verification**: `dotnet build Manufacture.slnx -o %TEMP%\opencode\manufacture-build` succeeded with 0 errors (pre-existing CS8602 warnings only). `dotnet test` passed **275/275**.
- **Pending**: Restart the app and complete the manual admin/reassignment/accept/receipt checks in the verification plan.

## Key Decisions & Trade-offs

- **Terminal-first admin UX**: Selecting a POS is more direct than selecting a rep, and it resolves the rep via `AssignedEmployeeId`, guaranteeing rep, terminal, and repository are mutually consistent.
- **`AssignedEmployeeId` is authoritative for resolution**: Matches the user's instruction and the terminal-assignment screen, even though `SalesRep.PosTerminalId` also exists; the latter is used only as a tie-break when a rep has multiple matching terminals.
- **Write all five fields**: Prevents partial assignments and makes receipt deduction work immediately without changing `DeductAndCompleteOrderAsync`.
- **Reassignment allowed for open orders**: Lets admins fix a wrong POS/repository; closed orders remain immutable.
- **Invalid terminals disabled rather than hidden**: Admins can see the full POS estate and understand why a terminal cannot take an order.
