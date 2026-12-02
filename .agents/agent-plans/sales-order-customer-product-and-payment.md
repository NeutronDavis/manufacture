# Plan: Sales Order Customer Products & Payment Fields

**Status**: Done (build + full test suite verified; manual UI walkthrough pending)
**Created**: 2026-11-30
**Implemented**: 2026-11-30
**Requested By**: User
**Areas**: `/Sales/Orders/Create` (Customer and staff flows)

## Summary

Two focused changes on the Sales order creation page:

1. **Customer product catalog** — for Customer users, the **Search Product** field must offer every distinct product that exists across the repositories, deduplicated, instead of the current recipe list that shows `0 available`. Customers should see each stocked product once with **no aggregated availability quantity** shown.
2. **Settlement fields** — for staff, auto-populate **Amount Paid (₦)** with the order total and keep it in sync until the cashier edits it manually. For Customer users, remove both **Discount (₦)** and **Amount Paid (₦)** inputs, and remove the related **Discount / Paid / Balance** summary rows.

No database schema changes are required.

## Scope

- **In-Product Catalog Scope**:
  - New repository-service query that returns distinct active recipes which have at least one repository stock row, including name, code, price, and output unit.
  - Customer order page uses that query for search options and hides the availability text.
- **In-Settlement Scope**:
  - JS auto-fill of `Amount Paid` from `subtotal - discount` for non-customer users, stopping once the field is manually edited.
  - Conditional rendering of Discount/Amount Paid inputs and Discount/Paid/Balance summary rows for customers.
- **Out-of-Scope**:
  - Customer custom pricing (`GetCustomPricesAsync`) and the price shown in the catalog; existing behavior is unchanged.
  - Stock enforcement for customer pre-orders (already bypassed) and any changes to `SalesService.CreateOrderAsync`.
  - Staff Pre-Order settling behavior (the service still forces `AmountPaid = 0` for pre-orders).
  - Hiding Discount/Amount Paid for staff who select the `PreOrder` flow type.
  - Any redesign of the order summary or POS terminal selector.

## Implementation Steps

### Phase 1: Repository Catalog Query

1. **Add a distinct stocked-product query** to `Manufacture.Library/Interfaces/IProductRepositoryService.cs`.
   - Add after `GetAllProductOptionsAsync`:
     - `Task<List<StockProductOptionDto>> GetStockedProductOptionsAsync(CancellationToken cancellationToken = default);`
   - *Dependencies*: None.

2. **Implement `GetStockedProductOptionsAsync`** in `Manufacture.Web/Services/ProductRepositoryService.cs`, next to `GetAllProductOptionsAsync`.
   - Query `_db.ProductRepositoryStocks` with `AsNoTracking()`, `Include(s => s.Recipe)`, and `Where(s => s.Recipe.IsActive)`.
   - Group client-side by `RecipeId` so a product stocked in several repositories appears once.
   - Map each group to `StockProductOptionDto`:
     - `RecipeId`, `Name`, `Code`, `OutputUnit`, `SellingPrice` from the recipe.
     - `AvailableQuantity = g.Sum(s => s.QuantityOnHand)` for completeness, even though the customer UI will not display it.
   - Order by `Name`.
   - Do **not** filter by repository active status: the user asked for distinct products across **all repositories**, so a product stocked only in an inactive repository is still included.
   - *Dependencies*: Depends on Step 1.

### Phase 2: Customer Page Data & Display

3. **Switch the customer product source** in `Manufacture.Web/Pages/Sales/Orders/Create.cshtml.cs`.
   - Replace the body of `GetAllProductsAsync` (currently `GetSellableProductsAsync` + `AvailableQuantity = 0`) with a call to `_repositoryService.GetStockedProductOptionsAsync(cancellationToken)`.
   - Both customer paths already use this helper: `OnGetAsync` when `IsCustomer` is true and `ReloadAsync` when re-rendering after a validation error.
   - Leave the staff path (`LoadProductsForTerminalAsync` → `GetProductsForRepositoryAsync`) untouched.
   - *Dependencies*: Depends on Step 2.

4. **Update the Search Product option text** in `Manufacture.Web/Pages/Sales/Orders/Create.cshtml`.
   - Server-rendered `<datalist id="productOptions">`:
     - Customer: show only the price per unit, e.g. `₦1,200 per loaf`; do **not** show any available quantity.
     - Staff: keep the existing `price · quantity unit available` text.
   - JS `renderProductOptions()`:
     - Use the existing `isCustomer` flag to apply the same conditional text when options are rebuilt.
     - `reloadProductsForTerminal()` remains staff-only (no customer terminal selector exists), so customer products are unaffected there.
   - The `productsJson` payload can stay as-is; `available` is simply not displayed for customers.
   - *Dependencies*: Depends on Step 3.

### Phase 3: Settlement Fields

5. **Hide customer settlement inputs/rows** in `Manufacture.Web/Pages/Sales/Orders/Create.cshtml`.
   - Wrap the existing `grid grid-cols-2` block containing **Discount (₦)** and **Amount Paid (₦)** in `@if (!Model.IsCustomer)`.
   - In the summary card:
     - Keep **Items**, **Subtotal**, and **Total** for both roles.
     - Wrap the **Discount** summary row in `@if (!Model.IsCustomer)`.
     - Wrap the **Paid** and **Balance** summary rows in `@if (!Model.IsCustomer)`.
   - Keep the existing customer-only `Payment: Customer Credit` panel and the Remarks field for both roles.
   - No page-model changes are needed: `OnPostAsync` already forces `Discount = 0` and `AmountPaid = 0` for customers.
   - *Dependencies*: None (parallel with Phase 2).

6. **Auto-populate Amount Paid for staff** in the page script of `Manufacture.Web/Pages/Sales/Orders/Create.cshtml`.
   - Add state near `let basket = [];`:
     - `let paidTouched = false;`
   - In `render()`:
     - Read `discountInput` and `paidInput` with null-safe lookups.
     - Compute `subtotal`, `discount`, and `total` as today.
     - Before reading the paid value: `if (paidInput && !paidTouched) { paidInput.value = total.toFixed(2); }`
     - Then read `paid` from the (possibly updated) input.
   - Replace the current `OrderInput_AmountPaid` input listener with one that sets `paidTouched = true` before calling `render()`:
     - Manual edits stop further auto-sync, allowing partial payments.
     - Basket quantity changes and discount edits continue to update the field while `paidTouched` is false.
   - Guard the summary updates so missing customer elements do not throw:
     - Update `summaryDiscount`, `summaryPaid`, and `summaryBalance` only when the element exists (`if (el) el.textContent = ...`).
     - `summaryCount`, `summarySubtotal`, and `summaryTotal` continue to render for everyone.
   - *Dependencies*: Depends on Step 5.

## Relevant Files & Symbols

- `Manufacture.Library/Interfaces/IProductRepositoryService.cs`: add `GetStockedProductOptionsAsync`.
- `Manufacture.Web/Services/ProductRepositoryService.cs`: implement the query alongside `GetAllProductOptionsAsync`, `GetProductsForRepositoryAsync`, and `GetProductTotalsAsync` (reference patterns).
- `Manufacture.Library/Models/DTOs/ProductRepositoryDtos.cs`: `StockProductOptionDto` is reused unchanged.
- `Manufacture.Web/Pages/Sales/Orders/Create.cshtml.cs`: `GetAllProductsAsync`, `OnGetAsync` customer branch, `ReloadAsync` customer branch.
- `Manufacture.Web/Pages/Sales/Orders/Create.cshtml`: `productsJson`, `productOptions` datalist, `renderProductOptions`, settlement input grid, summary rows, `render()` and input listeners.
- `Manufacture.Web/Services/SalesService.cs`: reference only — `CreateOrderAsync` already forces customer discount/paid to 0 and does not enforce stock for pre-orders.

## Verification Plan

1. **Automated**:
   - `dotnet build Manufacture.slnx`
   - `dotnet test Manufacture.Tests/Manufacture.Tests.csproj`
   - If the running `Manufacture.Web` process locks `bin\Debug`, use an output override such as `-o %TEMP%\opencode\manufacture-build`.
2. **Manual — Customer catalog**:
   - Sign in as a Customer and open `/Sales/Orders/Create`.
   - Confirm the Search Product dropdown lists each stocked product exactly once, even when the same product has stock in multiple repositories.
   - Confirm no availability quantity is shown for customers and that products not stocked in any repository are absent.
   - Add several products and confirm the basket and totals work; placing the pre-order succeeds.
3. **Manual — Customer settlement**:
   - Confirm **Discount (₦)** and **Amount Paid (₦)** inputs are gone.
   - Confirm the summary shows Items / Subtotal / Total only (no Discount, Paid, or Balance rows), and the customer credit panel remains.
   - Confirm the submitted order stores `Discount = 0` and `AmountPaid = 0`.
4. **Manual — Staff settlement**:
   - Sign in as staff (SuperAdmin/SalesRep/StoreManager) and open `/Sales/Orders/Create`.
   - Add items: Amount Paid equals the order total; changing quantities or Discount keeps it in sync.
   - Type a partial amount: it stays fixed while items or discount change, and Balance reflects it.
   - Confirm staff product options still show terminal-repository availability and that switching POS terminals reloads products as before.
5. **Regression**:
   - Check no JavaScript console errors on the customer page after the summary rows are removed.

## Context & Decisions Log

- **2026-11-30**: "in the /Sales/Orders/Create page , as a Customer, the customer user should see all the product accross all the repository when sellecting a product in the `Search Product` field"
- **2026-11-30**: "purpulate the remove the `Amount Paid (₦)` field with the total ammount of the item but remove the `Discount (₦)` and the `Amount Paid (₦)` field for Customer users"
- **2026-11-30** (user choice): Customer list uses the **union of products stocked in repositories**, deduplicated, with **no summed quantity displayed**.
- **2026-11-30** (user choice): Amount Paid follows the order total **until the cashier manually edits it**, then stops auto-syncing.
- **2026-11-30** (user choice): Customers also lose the **Discount / Paid / Balance summary rows**, not just the two inputs.
- **2026-11-30** (interpretation confirmed by choices): "Amount Paid auto-populates with the total" applies to staff users; Customer users do not see the field at all.

## Execution Notes

- **2026-11-30**: Steps 1–6 implemented as planned.
  - `IProductRepositoryService.GetStockedProductOptionsAsync` added; `ProductRepositoryService` returns distinct active recipes present in any repository stock row, with summed quantity available for internal use only.
  - `CreateModel.GetAllProductsAsync` now calls the new query for the customer GET and customer validation re-render paths.
  - Customer datalist and JS option text show `₦price per unit` with no availability quantity; staff option text is unchanged.
  - Customer users no longer see the Discount/Amount Paid inputs or the Discount/Paid/Balance summary rows; JS guards those missing elements.
  - Staff Amount Paid auto-follows `subtotal − discount` until the cashier edits the field (`paidTouched`), and resets to auto-follow when the POS terminal changes the basket.
- **Verification**: `dotnet build Manufacture.slnx -o %TEMP%\opencode\manufacture-build` succeeded with 0 errors (pre-existing CS8602 warnings only). `dotnet test` passed **275/275** with output redirected to `%TEMP%\opencode\manufacture-test` (repository marker already present there).
- **Pending**: Restart the app and complete the manual customer/staff UI checks in the verification plan.

## Key Decisions & Trade-offs

- **Dedicated service query vs. reusing `GetProductTotalsAsync`**: A dedicated `GetStockedProductOptionsAsync` returns exactly the deduplicated catalog with prices in one place, instead of loading totals and joining them back to recipes in the page model.
- **All repositories, active recipes**: The union intentionally ignores repository active status per "across all the repository", but excludes inactive recipes because `CreateOrderAsync` rejects them.
- **No customer availability text**: Stock is informational only for pre-orders and is not enforced; hiding it avoids implying a reservation or limit.
- **Auto-follow with a stop on manual edit**: Gives cashiers a useful default while preserving partial-payment entry. Always-overwriting would break partial payments; prefill-once would go stale as the basket changes.
- **Client-only settlement visibility**: The server already zeroes customer discount/paid, so hiding the controls needs no service change and keeps API behavior stable.
