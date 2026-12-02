# Plan: Pre-Order Actions & Dashboard Links

**Status**: Done (build + full test suite verified; manual UI walkthrough pending)
**Created**: 2026-12-01
**Implemented**: 2026-12-01
**Requested By**: User
**Areas**: `/Sales/PreOrderSchedule`, `/Sales/Orders/Details`, `/Dashboard` (Customer)

## Summary

Three small changes to keep stock deduction in staff hands and make customer pre-orders easier to open:

1. Remove the **Collect & Deduct** action from `/Sales/PreOrderSchedule` (customer-only page).
2. Remove the **Complete Sale & Deduct** button from `/Sales/Orders/Details`; keep the Receipt link for staff.
3. On the Customer dashboard, make each row in **Daily Standing Pre-Orders** a link to `/Sales/PreOrderSchedule/Details/{id}`.

A small server-side guard is included so a Customer cannot invoke the deduction POST directly after the button is hidden.

## Scope

- **In-Scope**:
  - PreOrderSchedule table action cleanup.
  - Orders Details header action cleanup.
  - Customer dashboard pre-order row links.
  - Deny Customer (and ProductionManager) on the receipt deduction POST as defense-in-depth.
- **Out-of-Scope**:
  - Removing deduction controls from `/Sales/Orders/Receipt` for staff.
  - Changing stock-ledger or order-completion logic.
  - Broadening customer access rules on `/Sales/Orders/Index` or `/Sales/Orders/Details`.
  - Redesigning the PreOrderSchedule or dashboard layouts.
  - Any database/schema changes.

## Implementation Steps

1. **Remove Collect & Deduct from the customer pre-order schedule** in `Manufacture.Web/Pages/Sales/PreOrderSchedule/Index.cshtml`.
   - Delete the conditional `<form method="post" asp-page="/Sales/Orders/Receipt" asp-page-handler="PrintAndDeduct">…</form>` block (currently lines ~183–191) inside the Action cell.
   - Keep the **Details** link (`/Sales/PreOrderSchedule/Details`) and all other row content.
   - The page model already redirects non-Customer roles away, so no role check is needed in the view.
   - *Dependencies*: None.

2. **Remove Complete Sale & Deduct from order details** in `Manufacture.Web/Pages/Sales/Orders/Details.cshtml`.
   - Delete the conditional `<form method="post" asp-page="/Sales/Orders/Receipt" asp-page-handler="PrintAndDeduct">…</form>` block (currently lines ~28–36).
   - Keep the **Receipt** link, **Back to Orders**, and all other actions.
   - No page-model change is required; `CanManageSales` still governs the remaining actions.
   - *Dependencies*: None (parallel with Step 1).

3. **Make customer dashboard pre-orders clickable** in `Manufacture.Web/Pages/Dashboard/Index.cshtml`.
   - In the Customer dashboard block, replace each `<div class="p-3 rounded-xl bg-base-200/60 border border-base-300 flex items-center justify-between gap-3 text-xs">` row (currently lines ~486–496) with an `<a>` that keeps the same layout classes and adds `hover:bg-base-200 transition-colors`:
     - `asp-page="/Sales/PreOrderSchedule/Details"` and `asp-route-id="@preOrder.Id"`.
     - `title="Open pre-order details"`.
   - The list is already limited to the signed-in customer (`GetPreOrdersAsync(VendorAccount.Id)`) and the Details page re-checks ownership, so no model change is needed.
   - *Dependencies*: None (parallel with Steps 1–2).

4. **Guard the deduction POST for non-staff roles** in `Manufacture.Web/Pages/Sales/Orders/Receipt.cshtml.cs`.
   - At the start of `OnPostPrintAndDeductAsync`, read the role with `HttpContext.Session.GetRoleId()`.
   - If the role is `Customer` or `ProductionManager`, set `TempData["ErrorMessage"]` and redirect back to the page (or `Forbid()`); do not call `DeductAndCompleteOrderAsync`.
   - Add `using Manufacture.Services;` for `GetRoleId` if it is not already imported.
   - This ensures hiding the button is not the only protection; staff deduction flows are unchanged.
   - *Dependencies*: None.

## Relevant Files & Symbols

- `Manufacture.Web/Pages/Sales/PreOrderSchedule/Index.cshtml`: Action cell with the `PrintAndDeduct` form.
- `Manufacture.Web/Pages/Sales/PreOrderSchedule/Index.cshtml.cs`: customer-only guard (reference; no change).
- `Manufacture.Web/Pages/Sales/PreOrderSchedule/Details.cshtml.cs`: ownership check for the target page (reference; no change).
- `Manufacture.Web/Pages/Sales/Orders/Details.cshtml`: header actions.
- `Manufacture.Web/Pages/Sales/Orders/Receipt.cshtml.cs`: `OnPostPrintAndDeductAsync`.
- `Manufacture.Web/Pages/Dashboard/Index.cshtml`: Customer dashboard `Daily Standing Pre-Orders` list.
- `Manufacture.Web/Pages/Dashboard/Index.cshtml.cs`: `DailyStandingPreOrders` already scoped to the customer.
- `Manufacture.Web/Services/SessionUserExtensions.cs`: `GetRoleId()` used by the POST guard.

## Verification Plan

1. **Automated**:
   - `dotnet build Manufacture.slnx`
   - `dotnet test Manufacture.Tests/Manufacture.Tests.csproj`
   - If the running app locks `bin\Debug`, use `-o %TEMP%\opencode\...` and keep the `Manufacture.slnx` marker beside the output for `RbacSeedScriptTests`.
2. **Customer — PreOrderSchedule**:
   - Sign in as a Customer and open `/Sales/PreOrderSchedule`.
   - Confirm no **Collect & Deduct** button appears on any row; the **Details** link still works.
   - Confirm stock is unchanged after visiting the page.
3. **Customer — Dashboard links**:
   - Open `/Dashboard` as a Customer; click each row under **Daily Standing Pre-Orders**.
   - Confirm each navigates to `/Sales/PreOrderSchedule/Details/{id}` for that order and shows the correct order.
   - Confirm a link cannot open another customer's order (Details redirects with an error).
4. **Staff — Orders Details**:
   - Open `/Sales/Orders/Details/{id}` as staff; confirm **Complete Sale & Deduct** is gone and **Receipt** remains.
   - Open the Receipt page and confirm staff can still print/deduct stock normally.
5. **Security guard**:
   - As a Customer, attempt a direct POST to `/Sales/Orders/Receipt?handler=PrintAndDeduct` for one of their pre-orders.
   - Confirm the deduction is refused and no stock movement is created.

## Context & Decisions Log

- **2026-12-01**: "in the `/Sales/PreOrderSchedule` page , the customer should not see the `Collect & Deduct` button on any any oder"
- **2026-12-01**: "in the `/Sales/Orders/Details/` page, remove the `Complete Sale & Deduction` button"
- **2026-12-01**: "in the `/Dashboard` page , for a Customer user, the order list in the `Daily Standing Pre-Orders` section should be clikable, and when it's been cliked, it should take the customer user to the `/Sales/PreOrderSchedule/Details` of that oder"

## Execution Notes

- **2026-12-01**: Steps 1–4 implemented as planned.
  - `PreOrderSchedule/Index.cshtml`: Collect & Deduct form removed; Details link retained.
  - `Orders/Details.cshtml`: Complete Sale & Deduct form removed; Receipt link retained.
  - `Dashboard/Index.cshtml`: each customer pre-order row is now an anchor to `/Sales/PreOrderSchedule/Details/{id}` with a hover state.
  - `Receipt.cshtml.cs`: `OnPostPrintAndDeductAsync` now refuses Customer and ProductionManager roles before calling the deduction service.
- **Verification**: `dotnet build Manufacture.slnx -o %TEMP%\opencode\manufacture-build` succeeded with 0 errors (pre-existing CS8602 warnings only). `dotnet test` passed **275/275** (repository marker + scripts junction recreated in `%TEMP%\opencode` because temp cleanup had removed them).
- **Pending**: Restart the app and complete the manual customer/staff checks in the verification plan.

## Key Decisions & Trade-offs

- **Unconditional removal on PreOrderSchedule**: The page already redirects every non-Customer role, so there is no staff variant that needs the button.
- **Keep Receipt as the staff deduction surface**: Removing the Details shortcut does not remove staff ability; the Receipt page retains its print/deduct actions.
- **Whole-row link on the dashboard**: Matches "order list should be clickable" and avoids adding a separate button. Existing layout classes are preserved.
- **POST guard included**: Hiding a button is not authorization. Blocking Customer/ProductionManager on the handler prevents direct invocation without affecting staff.
