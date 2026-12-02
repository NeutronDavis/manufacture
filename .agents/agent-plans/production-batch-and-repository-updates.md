# Plan: Production Batch & Repository Updates

**Status**: Done (build + test suite verified; manual UI walkthrough pending)
**Created**: 2026-11-30
**Implemented**: 2026-11-30
**Requested By**: User
**Areas**: `/Production/Repositories/Details`, `/Production/Batches/Create`, `/Production/Batches`

## Summary

Three focused fixes in the Production module:

1. **Multi-product stock transfer** — on `Production/Repositories/Details`, replace the single Product + Quantity selector in the **Transfer Stock** form with an add/remove row editor, so one transfer can move several products to the destination repository. Transfers are **all-or-nothing**.
2. **Optional batch notes** — on `Production/Batches/Create`, the `Notes` field is currently implicitly required by ASP.NET Core model validation (non-nullable `string` with `<Nullable>enable</Nullable>`), even though the markup has no `required` attribute. Make it genuinely optional.
3. **Remove cost KPI** — on `Production/Batches`, remove the **Total Material Cost** stat card and its now-dead JavaScript/data attributes.

## Scope

- **In-Scope**:
  - `TransferStockInputDto` / `ProductRepositoryService.TransferStockAsync` multi-line support.
  - Transfer form UI + row-editor script on the repository Details page.
  - `ProductionBatchCreateDto.Notes` nullability.
  - Removal of the `Total Material Cost` stat and related dead code on the Batches index.
- **Out-of-Scope**:
  - Database schema changes / migrations (no new columns needed).
  - Changes to the Add / Set Up Product form or Adjust form.
  - Batch material-cost calculations, batch-cost columns elsewhere, or the batch Details page.
  - New automated test project coverage for repository services (no existing harness for DB-backed services).

## Implementation Steps

### Phase 1: Multi-Product Stock Transfer

1. **Reshape the transfer DTO** in `Manufacture.Library/Models/DTOs/ProductRepositoryDtos.cs`.
   - Replace `TransferStockInputDto.RecipeId` and `.Quantity` with:
     - `public List<TransferStockLineInputDto> Lines { get; set; } = new();`
   - Add `TransferStockLineInputDto`:
     - `[Range(1, int.MaxValue)] public int RecipeId { get; set; }`
     - `[Range(0.001, 1000000)] public decimal Quantity { get; set; }`
   - Keep `FromRepositoryId`, `ToRepositoryId`, `Notes`.
   - Make `Notes` nullable (`string?`) so the tag helper does not render an implicit `required` on the transfer form; `ProductStockLedger.ApplyAsync` already accepts a non-null string, and the service will coalesce with `?? string.Empty`.
   - *Dependencies*: None.

2. **Update `ProductRepositoryService.TransferStockAsync`** in `Manufacture.Web/Services/ProductRepositoryService.cs`.
   - Keep the existing same-repository check.
   - Normalize `var lines = (dto.Lines ?? new List<TransferStockLineInputDto>())`.
   - Throw `InvalidOperationException` with user-facing messages when:
     - `lines.Count == 0` → "Add at least one product to transfer."
     - any line has `RecipeId <= 0` or `Quantity <= 0` → "Each transfer line needs a product and a quantity greater than zero."
     - duplicate `RecipeId` values → "Each product can only appear once in a transfer."
   - Generate **one** `referenceNumber` (`TRF-...`) for the whole transfer so all movements are grouped.
   - Loop the lines and call `_ledger.ApplyAsync` twice per line (TransferOut from `FromRepositoryId`, TransferIn to `ToRepositoryId`), then call `_db.SaveChangesAsync(cancellationToken)` **once** after the loop.
   - Rationale: `ProductStockLedger.ApplyAsync` mutates tracked entities without saving, and `SaveChangesAsync` is transactional. An insufficient-stock exception mid-loop therefore leaves the database untouched and the redirect discards the scoped `DbContext` changes — this is the all-or-nothing behaviour.
   - *Dependencies*: Depends on Step 1.

3. **Update the page model** `Manufacture.Web/Pages/Production/Repositories/Details.cshtml.cs`.
   - No signature changes needed beyond the new DTO shape.
   - In `LoadAsync`, keep `TransferInput.FromRepositoryId = id;` and ensure at least one editable row exists:
     - `if (TransferInput.Lines.Count == 0) TransferInput.Lines.Add(new TransferStockLineInputDto());`
   - Optionally include the line count in the success message, e.g. "Stock transferred for N product(s)."
   - Keep the existing `CanEditAsync` guard and `InvalidOperationException` → `TempData["ErrorMessage"]` handling.
   - *Dependencies*: Depends on Steps 1–2.

4. **Replace the Transfer Stock form markup** in `Manufacture.Web/Pages/Production/Repositories/Details.cshtml`.
   - Keep the To Repository select (`asp-for="TransferInput.ToRepositoryId"`) and Notes input (`asp-for="TransferInput.Notes"`).
   - Replace the single Product/Quantity block with:
     - A `<div id="transferLines" class="space-y-2">` container.
     - A `@for (var i = 0; i < Model.TransferInput.Lines.Count; i++)` loop rendering one `.transfer-line-row` per line:
       - Product select named `TransferInput.Lines[@i].RecipeId` (`required`), options from `Model.Stock` labelled `ProductName — N unit available`.
       - Quantity input named `TransferInput.Lines[@i].Quantity` (`type="number"`, `min="0.001"`, `step="0.001"`, `required`).
       - A per-row availability hint (`Available: N unit`).
       - A `type="button"` remove button.
     - An **Add Product** `type="button"` button (id `addTransferLine`) matching the visual style of `Production/Batches/Create`.
   - If `Model.Stock.Count == 0`, render a short "No products available to transfer." note instead of a stack of empty rows (keep the form disabled/without options).
   - Add `@using System.Text.Json` and an `@section Scripts` block (none exists on this page today) that:
     - Serializes `Model.Stock` to a JSON dictionary keyed by `RecipeId` with `available` and `unit`.
     - Clones the first row for **Add Product**, resets the cloned select/quantity, appends it, and reindexes names via a `Lines[<n>]` regex.
     - Updates the availability hint and sets the quantity input's `max` when the product changes.
     - Removes a row unless it is the only row, then reindexes.
   - *Dependencies*: Depends on Steps 1–3.

### Phase 2: Optional Batch Notes

5. **Make `ProductionBatchCreateDto.Notes` optional** in `Manufacture.Library/Models/DTOs/ProductionDtos.cs`.
   - Change `public string Notes { get; set; } = string.Empty;` to `public string? Notes { get; set; } = string.Empty;`.
   - This removes the implicit `[Required]` ASP.NET Core applies to non-nullable reference types under `<Nullable>enable</Nullable>`, which is the source of the current validation/required behaviour.
   - No view change is required: `Create.cshtml` already labels it "Optional production notes" with no `required` attribute.
   - `ProductionService.CreateBatch` already handles null via `dto.Notes?.Trim() ?? string.Empty`.
   - Do **not** change other `Notes` properties (their pages do not validate `ModelState` the same way).
   - *Dependencies*: None (parallel with Phase 1).

### Phase 3: Remove Total Material Cost KPI

6. **Remove the KPI and related dead code** in `Manufacture.Web/Pages/Production/Batches/Index.cshtml`.
   - Delete the `totalCostSum` local in the `@{ }` block.
   - Delete the entire fourth `stat` block (the `fa-wallet` / **Total Material Cost** card with `id="kpiTotalCost"` and `id="kpiCostDesc"`). The stats container keeps the remaining three cards.
   - Delete `data-cost="@batch.TotalBatchCost"` from each `.batch-row`.
   - In the page script:
     - Remove the `naira(...)` helper (after the KPI removal it has no remaining callers).
     - Remove `totalCost` from the `let ... = 0` accumulator declaration.
     - Remove `const cost = parseFloat(...)` and `totalCost += cost;`.
     - Remove the `kpiCost` / `kpiCostDesc` update block.
   - Update the page subtitle to drop the now-irrelevant "material costs" wording, e.g. "Review all production runs, yield variance, and shift output."
   - `ProductionBatch.TotalBatchCost` and any other cost displays (Details page, production dashboard) remain unchanged.
   - *Dependencies*: None (parallel with Phases 1–2).

## Relevant Files & Symbols

- `Manufacture.Library/Models/DTOs/ProductRepositoryDtos.cs`: `TransferStockInputDto` (to reshaped), new `TransferStockLineInputDto`.
- `Manufacture.Web/Services/ProductRepositoryService.cs`: `TransferStockAsync` loop + validation; uses `ProductStockLedger.ApplyAsync`.
- `Manufacture.Web/Services/ProductStockLedger.cs`: reference only — validates stock and throws `InvalidOperationException` without saving.
- `Manufacture.Library/Interfaces/IProductRepositoryService.cs`: signature unchanged (`TransferStockAsync(TransferStockInputDto, string, CancellationToken)`).
- `Manufacture.Web/Pages/Production/Repositories/Details.cshtml.cs`: `TransferInput`, `LoadAsync`, `OnPostTransferAsync`.
- `Manufacture.Web/Pages/Production/Repositories/Details.cshtml`: Transfer Stock card, `@section Scripts`.
- `Manufacture.Web/Pages/Production/Batches/Create.cshtml`: reference for the add/remove line-row editor pattern and `@section Scripts` structure.
- `Manufacture.Library/Models/DTOs/ProductionDtos.cs`: `ProductionBatchCreateDto.Notes`.
- `Manufacture.Web/Services/ProductionService.cs`: `CreateBatch` (null-safe Notes handling — no change needed).
- `Manufacture.Web/Pages/Production/Batches/Index.cshtml`: KPI stat card and filter script.
- `Manufacture.Web/Pages/Production/Batches/Create.cshtml`: already optional-label Notes input (no change).

## Verification Plan

1. **Automated**:
   - `dotnet build Manufacture.slnx`
   - `dotnet test Manufacture.Tests/Manufacture.Tests.csproj`
2. **Manual — Multi-product transfer**:
   - Open `/Production/Repositories/Details/{id}` for a repository with at least two stocked products.
   - Add two product rows with valid quantities, submit, and confirm:
     - Success message appears.
     - Both products' On Hand decrease by the entered amounts.
     - Destination repository's On Hand increase by the same amounts.
     - Movement History shows paired Transfer Out / Transfer In rows sharing one `TRF-...` reference.
   - Attempt a transfer where one line exceeds available stock; confirm an error naming the product appears and **no** balances or movements changed for any line.
   - Select the same product twice; confirm the validation error appears.
   - Add/remove rows repeatedly and submit; confirm the posted rows bind correctly (no stale indexes).
3. **Manual — Optional notes**:
   - Open `/Production/Batches/Create`, leave Notes blank, fill operator and one product line, submit.
   - Confirm the batch is created without a "Notes field is required" error, and Details shows no notes line.
   - Confirm entering notes still persists them.
4. **Manual — Batches KPI**:
   - Open `/Production/Batches`; confirm only three KPI cards remain (Total Batches, Total Units Produced, Yield Compliance).
   - Exercise search, category, date, and status filters; confirm the remaining KPI values still update correctly.
   - Confirm no console errors (no references to removed elements/helpers).

## Context & Decisions Log

- **2026-11-30**: "in the `/Production/Repositories/Details` page, the `Transfer Stock` form should be able to sellect multiple `Product` for transfer"
- **2026-11-30**: "in the `/Production/Batches/Create` page, the `Notes` field should not be requiered"
- **2026-11-30**: "in the `/Production/Batches` page, remove the moneytory valy KPI `Total Material Cost`"
- **2026-11-30** (user choice): Transfer UI uses **add/remove product rows**, each with its own Product + Quantity, sharing one destination and notes.
- **2026-11-30** (user choice): Transfers are **all-or-nothing**; insufficient stock on any line aborts the whole transfer.
- **2026-11-30** (user choice): KPI removal includes the **card plus dead JS/data**, not just the markup.

## Execution Notes

- **2026-11-30**: Steps 1–6 implemented as planned.
  - `TransferStockInputDto` now carries `Lines`; `ProductRepositoryService.TransferStockAsync` validates and applies all lines before one `SaveChangesAsync`.
  - Transfer Stock UI is a row editor (`#transferLines`, `Add Product`, per-row availability + max hint); empty-stock repositories see a note and a disabled Transfer button.
  - `ProductionBatchCreateDto.Notes` is now `string?`.
  - Total Material Cost KPI, `totalCostSum`, `data-cost`, `naira()`, and cost-total JS were removed from the Batches index.
- **Verification**: A running `Manufacture.Web` process (PID 16976) locked `bin\Debug`, so builds/tests were run with `-o` into `%TEMP%\opencode`. `dotnet build Manufacture.slnx` succeeded (0 errors, pre-existing CS8602 warnings only). `dotnet test` passed 269/275 initially; the 6 `RbacSeedScriptTests` failures were an artifact of the temporary output directory (repository-root discovery), and all 6 passed when a `Manufacture.slnx` marker + `scripts` junction were present beside the temp output.
- **Pending**: Restart the app and complete the manual UI checks in the verification plan.

## Key Decisions & Trade-offs

- **Line list vs. multi-select**: Rows allow a different quantity per product (realistic for stock transfers) and reuse the proven editor pattern from Batches/Create. A multi-select with one shared quantity was rejected as too restrictive.
- **Atomic by construction**: The ledger intentionally defers `SaveChanges`; applying all lines before one save gives all-or-nothing without an explicit transaction wrapper.
- **Nullable `Notes` instead of `[ValidateNever]`**: `string?` matches the existing null-safe service code and keeps the DTO honest about the optional value. `[ValidateNever]` would silently disable future validation attributes on the field.
- **Shared transfer reference number**: Keeps one logical transfer traceable across multiple movement rows.
- **Scope discipline**: Batch cost values remain available on batch Details and dashboards; only the index KPI is removed, per the request.
