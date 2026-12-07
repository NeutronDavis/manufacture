# Plan: Fix Admin Dashboard Login Crash (SQL Timeout)

**Status**: Done

## Summary
After logging in as admin, `/Dashboard` throws an unhandled `SqlException: Execution Timeout Expired` (inner `Win32Exception 258`). The stack trace points to `Pages/Dashboard/Index.cshtml.cs:151` → `_productionService.GetAllRecipes()` → `ProductionService.GetAllRecipes` (`ProductionService.cs:260`). That query is **dead code**: `Model.TopRecipes` is never rendered anywhere in the dashboard views. The page also performs other non-role-gated loads (`Summary`, `RecentOrders`, `Fleet`, `RecentFuelLogs`, vendor orders/pre-orders for non-customer roles), so an unnecessary database call is the first thing to run for every login.

Recommended fix: remove the dead data loads and gate every remaining data source behind the role that renders it, so the admin dashboard only queries what the admin UI needs (`GetOverview`). Additionally, catch SQL timeout exceptions in the dashboard handler and show a warning banner instead of the developer exception page, because LocalDB was observed intermittently taking longer than the 30 s command timeout.

## Scope
- **In-Scope**:
  - Remove unused dashboard page-model properties and their loads: `Summary`, `RecentOrders`, `TopRecipes`, `Fleet`, `RecentFuelLogs`.
  - Load Sales Rep and Customer data only for those roles (delete the fallback `else` branches that populated mock data for everyone).
  - Keep the existing role-gated Store Manager and HR/Payroll blocks.
  - Add a timeout-safe warning path in the dashboard handler and render it at the top of the page.
- **Out-of-Scope**:
  - Converting synchronous service methods (`IProductionService.GetAllRecipes`, `ISuperAdminDashboardService.GetOverview`) to async.
  - Changing the LocalDB connection string or the SQL command timeout.
  - Replacing the customer card fallback text (`"Everyday Supermarket"` / `"VND-1002"`).
  - Broader dashboard redesign or the mock data still used by non-dashboard pages.

## Implementation Steps

### Phase 1: Remove dead dashboard data loads
1. In `Manufacture.Web/Pages/Dashboard/Index.cshtml.cs`, delete the unused properties:
   - `Summary` (`DashboardSummaryDto`), `RecentOrders` (`List<Order>`), `TopRecipes` (`List<Recipe>`), `Fleet` (`List<Vehicle>`), `RecentFuelLogs` (`List<FuelLog>`).
   - *Dependencies*: None.
2. Delete their assignments in `OnGetAsync`:
   - `Summary = _dashboardService.GetSummary();`
   - `RecentOrders = _salesService.GetAllOrders().Take(8).ToList();`
   - `TopRecipes = _productionService.GetAllRecipes();` ← this is the line that crashes admin login.
   - `Fleet = _logisticsService.GetAllVehicles();`
   - `RecentFuelLogs = _logisticsService.GetAllFuelLogs().Take(5).ToList();`
   - *Dependencies*: Depends on Step 1.
3. Remove the now-unused constructor dependencies and fields: `MockDashboardService`, `MockLogisticsService`, and `MockSalesService` (verify no remaining usage in the file before removing). Keep `IProductionService` for `GetProductionDashboard` (Production Manager block).
   - *Dependencies*: Depends on Step 2.

### Phase 2: Load only role-relevant data
4. Move the vendor/customer block into the Customer-only branch:
   - `VendorAccount` (via `_dbSalesService.GetCustomerByUserIdAsync`), `VendorOrders` (`GetOrdersAsync`), and `DailyStandingPreOrders` (`GetPreOrdersAsync`) must only run when `ActiveRoleId == UserRole.Customer`.
   - Delete the `else` branch that assigns a mock supermarket customer and loads every order/pre-order for all other roles.
   - *Dependencies*: Depends on Step 2.
5. Remove the Sales Rep `else` fallback that assigns `POS-01`, `PendingOrders`, and `RepTodayOrders` from the mock sales service for every non-SalesRep role. Only the `SalesRep` branch (DB-backed) should populate those properties.
   - *Dependencies*: Parallel with Step 4.
6. Result: `OnGetAsync` runs only the blocks for the signed-in role — SuperAdmin (`Overview`), ProductionManager (`GetProductionDashboard`), StoreManager (inventory), SalesRep (orders/terminal), Customer (vendor/pre-orders), HrPayrollManager (HR/payroll).
   - *Dependencies*: Depends on Steps 4 and 5.

### Phase 3: Degrade gracefully on database timeouts
7. Add to `IndexModel`:
   - `public string? DashboardWarning { get; set; }` (render-only banner text).
   - `ILogger<IndexModel>` constructor dependency for logging.
   - *Dependencies*: None.
8. Wrap the role-specific data loading in `OnGetAsync` in a `try/catch` for SQL timeouts only:
   - `catch (SqlException ex) when (ex.Number == -2)` (command timeout; the exception observed in the report).
   - Log with `_logger.LogWarning(...)`, set `DashboardWarning = "The database took too long to respond, so some dashboard data could not be loaded. Please refresh in a moment."`, and let the page render with whatever was loaded.
   - Do **not** catch all exceptions — genuine schema/logic errors must keep surfacing.
   - *Dependencies*: Depends on Steps 6 and 7.
9. In `Manufacture.Web/Pages/Dashboard/Index.cshtml`, render an alert above the role sections when `Model.DashboardWarning` is set (daisyUI `alert alert-warning`, with a refresh link to the same page).
   - *Dependencies*: Depends on Step 8.

## Relevant Files & Symbols
- `Manufacture.Web/Pages/Dashboard/Index.cshtml.cs`: `IndexModel` fields, properties, constructor, `OnGetAsync` role blocks.
- `Manufacture.Web/Pages/Dashboard/Index.cshtml`: role sections (`@if (Model.ActiveRoleId == ...)`); insert the warning banner near the top of the content container.
- `Manufacture.Web/Services/ProductionService.cs`: `GetAllRecipes` (line ~248) — reference for the failing stack; no change planned.
- `Manufacture.Web/Services/SuperAdminDashboardService.cs`: `GetOverview` (admin dashboard source) — called only for SuperAdmin after the cleanup.
- `Manufacture.Web/Services/MockDashboardService.cs`, `MockSalesService.cs`, `MockLogisticsService.cs`: no longer consumed by the dashboard page after cleanup (services remain registered for other callers).

## Verification Plan
1. **Automated**:
   - `dotnet build Manufacture.Web/Manufacture.Web.csproj -v q --nologo` → 0 errors.
   - `dotnet test Manufacture.Tests/Manufacture.Tests.csproj` → all tests pass.
2. **Manual**:
   - Ensure only one app instance is running and LocalDB is responsive:
     - `sqllocaldb stop MSSQLLocalDB` then `sqllocaldb start MSSQLLocalDB` (safe restart while the app is stopped).
     - `sqlcmd -S "(localdb)\MSSQLLocalDB" -d ManufactureDb -Q "SELECT COUNT(*) FROM Recipes"` returns quickly.
   - Run the app (`dotnet run --project Manufacture.Web --launch-profile https` or Visual Studio) and log in as admin. The dashboard must render the executive overview without the developer exception page, and the Output/console must not show a `GetAllRecipes` timeout.
   - Log in as Store Manager, HR/Payroll Manager, Production Manager, Sales Rep, and Customer in turn; each dashboard still renders its own data and no longer queries unrelated sources.
   - Timeout simulation (optional): hold a conflicting lock on a dashboard table from `sqlcmd` (e.g. `BEGIN TRAN; SELECT * FROM Recipes WITH (TABLOCKX, HOLDLOCK); WAITFOR DELAY '00:40';`) while loading the Production Manager dashboard, then confirm the warning banner appears instead of an unhandled exception page.

## Context & Decisions Log
- **2026-12-07**: User report: "i go an error after login as admin [screenshot]". Screenshot shows `Win32Exception: The wait operation timed out`, `SqlException: Execution Timeout Expired`, stack at `ProductionService.GetAllRecipes` (`ProductionService.cs:260`) called from `Dashboard/Index.cshtml.cs:151` (`TopRecipes = _productionService.GetAllRecipes();`).
- **2026-12-07**: LocalDB (`(localdb)\MSSQLLocalDB`, `ManufactureDb`, ~80 MB, 10 recipes / 25 inventory items) responds instantly to `sqlcmd`, so the query payload is not inherently heavy; the timeout is environmental/transient. The dashboard nevertheless should not call unused data sources.
- **2026-12-07**: Startup cache warm-up was already moved to a background task in Development (`Program.cs`) to stop Visual Studio's browser-launch timeout.
- **2026-12-07**: Execution complete. `IndexModel` now injects only `IProductionService`, `IInventoryService`, `IEmployeeService`, `IPayrollService`, `ISuperAdminDashboardService`, `ISalesService`, and `ILogger<IndexModel>`; the role-gated `LoadDashboardDataAsync` plus `SqlException` timeout guard and warning banner were added. `dotnet build` passed (0 errors) and `dotnet test` passed (275/275). An end-to-end check logged in as `admin@bakery.com` / `Password123!` against `https://localhost:7273` and received HTTP 200 with "Welcome back", the lifecycle section, no "An unhandled exception", and no warning banner. A running `Manufacture.Web` process had to be stopped before the build (PID 14588); the test server (PID 3044) was stopped afterwards.

## Key Decisions & Trade-offs
- **Remove `TopRecipes` instead of making `GetAllRecipes` async**: the property is never rendered, so removal is the minimal, correct fix for the reported stack trace. Converting the sync service API was rejected as a wider refactor with no dashboard benefit.
- **Role-gate all data loads**: reduces the admin dashboard to a single data source (`GetOverview`) and prevents future crashes from unrelated tables.
- **Catch only `SqlException.Number == -2`**: shows a friendly banner for the observed timeout without hiding genuine database/schema errors.
- **Keep LocalDB and the current connection string**: the database itself is small and fast when responsive; environment flakiness is addressed by graceful degradation rather than configuration changes.
