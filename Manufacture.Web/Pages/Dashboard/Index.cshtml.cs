using Manufacture.Library.Interfaces;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Data.SqlClient;
using Manufacture.Services;
using Manufacture.Models.DTOs;
using Manufacture.Models.Domain;

namespace Manufacture.Pages.Dashboard
{
    public class IndexModel : PageModel
    {
        private readonly IProductionService _productionService;
        private readonly IInventoryService _inventoryService;
        private readonly IEmployeeService _employeeService;
        private readonly IPayrollService _payrollService;
        private readonly ISuperAdminDashboardService _analytics;
        private readonly ISalesService _dbSalesService;
        private readonly ILogger<IndexModel> _logger;

        public IndexModel(
            IProductionService productionService,
            IInventoryService inventoryService,
            IEmployeeService employeeService,
            IPayrollService payrollService,
            ISuperAdminDashboardService analytics,
            ISalesService dbSalesService,
            ILogger<IndexModel> logger)
        {
            _productionService = productionService;
            _inventoryService = inventoryService;
            _employeeService = employeeService;
            _payrollService = payrollService;
            _analytics = analytics;
            _dbSalesService = dbSalesService;
            _logger = logger;
        }

        /// <summary>The seven-stage lifecycle shown on the executive quick-overview.</summary>
        public IReadOnlyList<LifecycleStage> Stages { get; } = new[]
        {
            new LifecycleStage("Orders Placed", "fa-solid fa-receipt", "info", LifecycleMetric.OrdersPlaced),
            new LifecycleStage("Produced", "fa-solid fa-bread-slice", "primary", LifecycleMetric.Produced),
            new LifecycleStage("Factory Defects", "fa-solid fa-ban", "warning", LifecycleMetric.FactoryDefects),
            new LifecycleStage("Sold", "fa-solid fa-basket-shopping", "success", LifecycleMetric.Sold),
            new LifecycleStage("Closing Stock", "fa-solid fa-warehouse", "accent", LifecycleMetric.Returned),
            new LifecycleStage("Damaged", "fa-solid fa-trash-can", "error", LifecycleMetric.Damaged),
            new LifecycleStage("Returns", "fa-solid fa-rotate-left", "neutral", LifecycleMetric.CustomerReturns)
        };

        /// <summary>Cumulative Today / This Week / This Month / This Year KPI cards.</summary>
        public ExecutiveOverviewDto Overview { get; set; } = new();

        public sealed record LifecycleStage(string Label, string IconClass, string Tone, LifecycleMetric Metric);

        public string ActiveRole { get; set; } = string.Empty;
        public int ActiveRoleId { get; set; }
        public string ActiveUserName { get; set; } = "Adekunle Johnson";

        // Executive / Shared data
        public List<ProductionBatch> TodayBatches { get; set; } = new();
        public ProductionDashboardDto ProductionDashboard { get; set; } = new();
        public int LowStockCount { get; set; }
        public string? DashboardWarning { get; set; }

        // Store Manager
        public List<StoreRequestDto> PendingStoreRequests { get; set; } = new();
        public List<SupplierDto> Suppliers { get; set; } = new();

        // Sales Rep
        public PosTerminal? AssignedTerminal { get; set; }
        public List<Order> PendingOrders { get; set; } = new();
        public List<Order> RepTodayOrders { get; set; } = new();
        public int RepCompletedTickets => RepTodayOrders.Count(o => o.Status == OrderStatus.Completed);

        // Vendor / Supermarket Client
        public Customer? VendorAccount { get; set; }
        public List<Order> VendorOrders { get; set; } = new();
        public List<Order> DailyStandingPreOrders { get; set; } = new();
        public int DailyPreOrderUnits => DailyStandingPreOrders.Sum(o => o.Items.Sum(i => i.Quantity));
        public decimal DailyPreOrderValue => DailyStandingPreOrders.Sum(o => o.TotalAmount);

        // HR & Payroll
        public List<EmployeeDto> Employees { get; set; } = new();
        public List<SalaryAdvanceListDto> PendingAdvances { get; set; } = new();
        public string MonthlyPayrollStatus { get; set; } = "Not Run";
        public string MonthlyPayrollStatusDetail { get; set; } = "No payroll generated for this month";
        public int GuarantorCompliancePercent { get; set; }
        public string GuarantorComplianceDetail { get; set; } = "No staff records yet";

        /// <summary>
        /// Deep link into /reports with the card's own context pre-applied, so an
        /// executive click lands on a report that is already scoped correctly.
        /// </summary>
        public static string ReportsUrl(string timeframe, string? category = null, int? repId = null)
        {
            var values = new List<string>
            {
                "module=Operational",
                "timeframe=" + Uri.EscapeDataString(timeframe),
                "view=table"
            };

            if (category != null) values.Add("category=" + Uri.EscapeDataString(category));
            if (repId.HasValue) values.Add("rep_id=" + repId.Value);

            return "/Reports?" + string.Join("&", values);
        }

        /// <summary>
        /// Lazy source records for the KPI record drawer. Kept on the page (not a
        /// minimal API route) so the session filter and the SuperAdmin guard apply.
        /// </summary>
        public IActionResult OnGetDrill(string? metric, string? timeframe, string? scope, DateTime? date)
        {
            var roleId = HttpContext.Session.GetRoleId();
            if (roleId != (int)UserRole.SuperAdmin)
            {
                return Forbid();
            }

            return new JsonResult(_analytics.GetKpiDetail(metric, timeframe, scope, date));
        }

        public async Task OnGetAsync(CancellationToken cancellationToken = default)
        {
            ActiveRoleId = HttpContext.Session.GetRoleId();
            ActiveRole = HttpContext.Session.GetRoleName();
            ActiveUserName = HttpContext.Session.GetString("UserName") ?? "Manager";

            try
            {
                await LoadDashboardDataAsync(cancellationToken);
            }
            catch (SqlException ex) when (ex.Number == -2)
            {
                _logger.LogWarning(ex, "Dashboard data load timed out for role {RoleId}.", ActiveRoleId);
                DashboardWarning = "The database took too long to respond, so some dashboard data could not be loaded. Please refresh in a moment.";
            }
        }

        /// <summary>
        /// Loads only the data the signed-in role's dashboard actually renders, so a slow
        /// database only affects the sections that need it.
        /// </summary>
        private async Task LoadDashboardDataAsync(CancellationToken cancellationToken)
        {
            if (ActiveRoleId == (int)UserRole.ProductionManager)
            {
                ProductionDashboard = _productionService.GetProductionDashboard(DateTime.UtcNow);
                TodayBatches = ProductionDashboard.Batches;
            }

            // Store Manager workspace reads from the database. The in-memory mock inventory
            // data is only used by the demo services and must not leak into this dashboard.
            if (ActiveRoleId == (int)UserRole.StoreManager)
            {
                var storeRequests = await _inventoryService.GetRequestsAsync(cancellationToken);
                PendingStoreRequests = storeRequests
                    .Where(r => r.Status == StoreRequestStatus.Pending)
                    .ToList();

                Suppliers = await _inventoryService.GetSuppliersAsync(cancellationToken: cancellationToken);
                LowStockCount = await _inventoryService.GetLowStockCountAsync(cancellationToken);
            }

            var currentUserId = HttpContext.Session.GetInt32("UserId");

            // Sales reps must see their own database orders and their assigned HR
            // employee terminal, not shared mock dashboard data.
            if (ActiveRoleId == (int)UserRole.SalesRep && currentUserId.HasValue)
            {
                var currentSalesRep = await _dbSalesService.GetSalesRepByUserIdAsync(currentUserId.Value, cancellationToken);
                var terminals = await _dbSalesService.GetTerminalsAsync(cancellationToken: cancellationToken);
                var orders = await _dbSalesService.GetOrdersAsync(cancellationToken);

                if (currentSalesRep != null)
                {
                    AssignedTerminal = terminals.FirstOrDefault(t => t.AssignedEmployeeId == currentSalesRep.EmployeeId)
                        ?? terminals.FirstOrDefault(t => t.TerminalCode == currentSalesRep.PosTerminalCode);
                    RepTodayOrders = orders
                        .Where(o => o.SalesRepId == currentSalesRep.Id
                            && o.OrderDate.Date == DateTime.UtcNow.Date
                            && o.Status != OrderStatus.Cancelled)
                        .ToList();
                    PendingOrders = orders
                        .Where(o => o.SalesRepId == currentSalesRep.Id && o.StockDeductedAt == null && o.Status != OrderStatus.Cancelled)
                        .ToList();
                }
            }

            // A customer must only ever see their own account, orders and pre-orders.
            if (ActiveRoleId == (int)UserRole.Customer && currentUserId.HasValue)
            {
                VendorAccount = await _dbSalesService.GetCustomerByUserIdAsync(currentUserId.Value, cancellationToken);

                if (VendorAccount != null)
                {
                    var dbOrders = await _dbSalesService.GetOrdersAsync(cancellationToken);
                    VendorOrders = dbOrders.Where(o => o.CustomerId == VendorAccount.Id).ToList();

                    DailyStandingPreOrders = (await _dbSalesService.GetPreOrdersAsync(VendorAccount.Id, cancellationToken))
                        .Where(o => o.Status != OrderStatus.Cancelled)
                        .Take(5)
                        .ToList();
                }
            }

            // HR & Payroll workspace reads from the database. The in-memory mock HR/payroll
            // data is only used by the demo dashboard summary and must not leak in here.
            if (ActiveRoleId == (int)UserRole.HrPayrollManager)
            {
                Employees = await _employeeService.GetAllAsync(cancellationToken: cancellationToken);

                PendingAdvances = (await _payrollService.GetAdvancesAsync(cancellationToken))
                    .Where(a => a.Status == "Active" && a.RemainingBalance > 0)
                    .ToList();

                var payrollRecords = await _payrollService.GetPayrollRecordsAsync(
                    DateTime.UtcNow.Month,
                    DateTime.UtcNow.Year,
                    cancellationToken);

                if (payrollRecords.Count == 0)
                {
                    MonthlyPayrollStatus = "Not Run";
                    MonthlyPayrollStatusDetail = "No payroll generated for this month";
                }
                else
                {
                    var paid = payrollRecords.Count(r => r.PaymentStatus == "Paid");
                    MonthlyPayrollStatus = paid == payrollRecords.Count
                        ? "Paid"
                        : paid > 0
                            ? "Partially Paid"
                            : "Processed";
                    MonthlyPayrollStatusDetail = paid == payrollRecords.Count
                        ? $"All {payrollRecords.Count} staff records paid"
                        : paid > 0
                            ? $"{paid} of {payrollRecords.Count} staff records paid"
                            : $"{payrollRecords.Count} staff records generated";
                }

                if (Employees.Count == 0)
                {
                    GuarantorCompliancePercent = 0;
                    GuarantorComplianceDetail = "No staff records yet";
                }
                else
                {
                    var complete = Employees.Count(HasCompleteGuarantor);
                    GuarantorCompliancePercent = (int)Math.Round(
                        complete * 100d / Employees.Count,
                        MidpointRounding.AwayFromZero);
                    GuarantorComplianceDetail = complete == Employees.Count
                        ? "All staff records complete"
                        : $"{Employees.Count - complete} staff record(s) missing details";
                }
            }

            // Executive quick-overview. Only the SuperAdmin control centre needs it;
            // every other role keeps its existing operational layout.
            if (ActiveRoleId == (int)UserRole.SuperAdmin)
            {
                Overview = _analytics.GetOverview();
            }
        }

        private static bool HasCompleteGuarantor(EmployeeDto employee)
        {
            return !string.IsNullOrWhiteSpace(employee.GuarantorName)
                && !string.IsNullOrWhiteSpace(employee.GuarantorPhone)
                && !string.IsNullOrWhiteSpace(employee.GuarantorAddress)
                && !string.IsNullOrWhiteSpace(employee.GuarantorOccupation);
        }
    }
}
