namespace RajuTentHouse.API.Security;

public static class PermissionCatalog
{
    public const string ClaimType = "permission";
    public static readonly string[] All =
    [
        "Dashboard.View",
        "Bookings.View", "Bookings.ViewFinancial", "Bookings.Create", "Bookings.Update", "Bookings.Cancel",
        "Customers.View", "Customers.Create", "Customers.Update", "Customers.Delete",
        "Inventory.View", "Inventory.Create", "Inventory.Update", "Inventory.AdjustStock", "Inventory.Categories.Manage", "Inventory.Adjustments.Approve",
        "Events.View", "Events.Manage", "Staff.View", "Staff.Manage", "Logistics.Manage", "Logistics.View",
        "Services.View", "Services.Manage", "Quotations.View", "Quotations.Create", "Quotations.Update",
        "Payments.View", "Payments.Create", "Payments.Refund",
        "Expenses.View", "Expenses.Create", "Expenses.Approve", "Income.View",
        "Users.View", "Users.Create", "Users.AssignRoles", "Users.Deactivate",
        "Reports.Operational", "Reports.Financial", "Settings.Manage", "Audit.View",
        "Gallery.Manage", "Notifications.Manage", "Suppliers.Manage", "Maintenance.Manage"
    ];

    public static readonly IReadOnlyDictionary<string, string[]> RolePermissions = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
    {
        ["Admin"] = All,
        ["Owner"] = All,
        ["Manager"] = ["Dashboard.View", "Bookings.View", "Bookings.ViewFinancial", "Bookings.Create", "Bookings.Update", "Bookings.Cancel", "Customers.View", "Customers.Create", "Customers.Update", "Inventory.View", "Inventory.Create", "Inventory.Update", "Inventory.AdjustStock", "Inventory.Categories.Manage", "Inventory.Adjustments.Approve", "Events.View", "Events.Manage", "Staff.View", "Staff.Manage", "Logistics.Manage", "Logistics.View", "Services.View", "Services.Manage", "Quotations.View", "Quotations.Create", "Quotations.Update", "Reports.Operational", "Gallery.Manage", "Notifications.Manage", "Suppliers.Manage", "Maintenance.Manage"],
        ["BookingStaff"] = ["Dashboard.View", "Bookings.View", "Bookings.Create", "Bookings.Update", "Customers.View", "Customers.Create", "Customers.Update", "Services.View", "Quotations.View", "Quotations.Create", "Quotations.Update"],
        ["Accountant"] = ["Dashboard.View", "Bookings.View", "Bookings.ViewFinancial", "Customers.View", "Quotations.View", "Payments.View", "Payments.Create", "Payments.Refund", "Expenses.View", "Expenses.Create", "Expenses.Approve", "Income.View", "Reports.Financial", "Reports.Operational"],
        ["InventoryManager"] = ["Dashboard.View", "Inventory.View", "Inventory.Create", "Inventory.Update", "Inventory.AdjustStock", "Inventory.Categories.Manage", "Inventory.Adjustments.Approve", "Events.View", "Logistics.View", "Logistics.Manage", "Maintenance.Manage", "Suppliers.Manage"],
        ["EventCoordinator"] = ["Dashboard.View", "Bookings.View", "Customers.View", "Inventory.View", "Events.View", "Events.Manage", "Staff.View", "Logistics.View", "Logistics.Manage", "Notifications.Manage"],
        ["Staff"] = ["Dashboard.View", "Events.View"],
        ["Auditor"] = ["Dashboard.View", "Reports.Operational", "Reports.Financial", "Audit.View"],
        ["Customer"] = []
    };

    public static string[] ForRoles(IEnumerable<string> roles) => roles
        .Where(RolePermissions.ContainsKey)
        .SelectMany(role => RolePermissions[role])
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();
}
