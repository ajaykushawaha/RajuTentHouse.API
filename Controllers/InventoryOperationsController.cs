using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RajuTentHouse.API.Data;
using RajuTentHouse.API.Models;
using RajuTentHouse.API.Security;

namespace RajuTentHouse.API.Controllers;

[ApiController, Authorize, Route("api/inventory-operations")]
public sealed class InventoryOperationsController(AppDbContext db) : ControllerBase
{
    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub") ?? "unknown";

    // Suppliers
    [HttpGet("suppliers"), RequirePermission("Inventory.View")]
    public async Task<IActionResult> Suppliers([FromQuery] string? search) {
        var q=db.Suppliers.AsNoTracking().AsQueryable(); if(!string.IsNullOrWhiteSpace(search)) q=q.Where(x=>x.Name.Contains(search)||(x.Phone!=null&&x.Phone.Contains(search))||(x.ContactPerson!=null&&x.ContactPerson.Contains(search)));
        return Ok(await q.OrderBy(x=>x.Name).Take(500).ToListAsync());
    }
    public sealed record SupplierInput(string Name,string? ContactPerson,string? Phone,string? Email,string? Address,string? TaxNumber,string? Notes,bool IsActive=true);
    [HttpPost("suppliers"), RequirePermission("Suppliers.Manage")]
    public async Task<IActionResult> AddSupplier(SupplierInput input) { if(string.IsNullOrWhiteSpace(input.Name)||input.Name.Trim().Length>160)return BadRequest(new{message="Supplier name is required (max 160 characters)."}); var x=new Supplier{Name=input.Name.Trim(),ContactPerson=input.ContactPerson,Phone=input.Phone,Email=input.Email,Address=input.Address,TaxNumber=input.TaxNumber,Notes=input.Notes,IsActive=input.IsActive}; db.Suppliers.Add(x); await db.SaveChangesAsync(); return Created($"/api/inventory-operations/suppliers/{x.Id}",x); }
    [HttpPut("suppliers/{id:guid}"), RequirePermission("Suppliers.Manage")]
    public async Task<IActionResult> UpdateSupplier(Guid id,SupplierInput input) { var x=await db.Suppliers.FindAsync(id); if(x is null)return NotFound(); if(string.IsNullOrWhiteSpace(input.Name))return BadRequest(new{message="Supplier name is required."}); x.Name=input.Name.Trim();x.ContactPerson=input.ContactPerson;x.Phone=input.Phone;x.Email=input.Email;x.Address=input.Address;x.TaxNumber=input.TaxNumber;x.Notes=input.Notes;x.IsActive=input.IsActive;await db.SaveChangesAsync();return Ok(x); }

    // Purchase orders. Receiving an order increases owned quantity and writes a stock ledger entry atomically.
    public sealed record PurchaseLineInput(Guid InventoryItemId,int Quantity,decimal UnitCost);
    public sealed record PurchaseInput(Guid SupplierId,string? Notes,List<PurchaseLineInput> Lines);
    [HttpGet("purchase-orders"), RequirePermission("Inventory.View")]
    public async Task<IActionResult> PurchaseOrders() { var list=await db.PurchaseOrders.AsNoTracking().Include(x=>x.Supplier).Include(x=>x.Lines).ThenInclude(x=>x.InventoryItem).OrderByDescending(x=>x.CreatedAtUtc).Take(300).ToListAsync(); return Ok(list.Select(PurchaseView)); }
    private static object PurchaseView(PurchaseOrder x) => new { x.Id, x.OrderNumber, x.SupplierId, supplier=x.Supplier is null?null:new {x.Supplier.Id,x.Supplier.Name}, x.OrderDateUtc, x.Status, x.Notes, x.CreatedAtUtc, x.ReceivedAtUtc, totalAmount=x.Lines.Sum(l=>l.Quantity*l.UnitCost), lines=x.Lines.Select(l=>new {l.Id,l.InventoryItemId,inventoryItem=l.InventoryItem is null?null:new {l.InventoryItem.Id,l.InventoryItem.Name,l.InventoryItem.Category,l.InventoryItem.Unit},l.Quantity,l.UnitCost,l.ReceivedQuantity}) };
    [HttpPost("purchase-orders"), RequirePermission("Suppliers.Manage")]
    public async Task<IActionResult> CreatePurchase(PurchaseInput input) {
        if(input.Lines is null||input.Lines.Count==0||input.Lines.Any(x=>x.Quantity<1||x.UnitCost<0))return BadRequest(new{message="Add at least one purchase line with a positive quantity and non-negative unit cost."});
        if(!await db.Suppliers.AnyAsync(x=>x.Id==input.SupplierId&&x.IsActive))return BadRequest(new{message="Choose an active supplier."});
        var ids=input.Lines.Select(x=>x.InventoryItemId).Distinct().ToArray(); if(await db.InventoryItems.CountAsync(x=>ids.Contains(x.Id)&&x.ArchivedAtUtc==null)!=ids.Length)return BadRequest(new{message="One or more inventory items do not exist or are archived."});
        var po=new PurchaseOrder{OrderNumber=$"PO-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}",SupplierId=input.SupplierId,Notes=input.Notes,CreatedByUserId=UserId,Status="Ordered",Lines=input.Lines.Select(l=>new PurchaseOrderLine{InventoryItemId=l.InventoryItemId,Quantity=l.Quantity,UnitCost=l.UnitCost}).ToList()}; db.PurchaseOrders.Add(po); await db.SaveChangesAsync(); return Created($"/api/inventory-operations/purchase-orders/{po.Id}",new {po.Id,po.OrderNumber,po.SupplierId,po.Status,po.Notes,po.CreatedAtUtc,totalAmount=po.Lines.Sum(l=>l.Quantity*l.UnitCost),lines=po.Lines.Select(l=>new {l.Id,l.InventoryItemId,l.Quantity,l.UnitCost,l.ReceivedQuantity})});
    }
    [HttpPost("purchase-orders/{id:guid}/receive"), RequirePermission("Inventory.AdjustStock")]
    public async Task<IActionResult> ReceivePurchase(Guid id) {
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        var po=await db.PurchaseOrders.Include(x=>x.Lines).ThenInclude(x=>x.InventoryItem).FirstOrDefaultAsync(x=>x.Id==id); if(po is null)return NotFound(); if(po.Status=="Received")return Conflict(new{message="This purchase order has already been received."}); if(po.Status=="Cancelled")return Conflict(new{message="Cancelled purchase orders cannot be received."});
        foreach(var line in po.Lines){ if(line.InventoryItem is null)return BadRequest(new{message="A purchase line references a missing inventory item."}); line.InventoryItem.QuantityTotal=checked(line.InventoryItem.QuantityTotal+line.Quantity); line.InventoryItem.PurchaseCost=line.UnitCost; line.InventoryItem.UpdatedAtUtc=DateTime.UtcNow; line.ReceivedQuantity=line.Quantity; db.StockTransactions.Add(new StockTransaction{InventoryItemId=line.InventoryItemId,Type="PurchaseReceived",Quantity=line.Quantity,Reference=po.OrderNumber,Notes="Purchase order received",CreatedByUserId=UserId}); }
        po.Status="Received";po.ReceivedAtUtc=DateTime.UtcNow;await db.SaveChangesAsync();await tx.CommitAsync();return Ok(PurchaseView(po));
    }

    // Stock movement ledger: adjustments are audited and guarded by quantity checks.
    [HttpGet("transactions"), RequirePermission("Inventory.View")]
    public async Task<IActionResult> Transactions([FromQuery] Guid? itemId,[FromQuery] int page=1,[FromQuery] int pageSize=50) { page=Math.Max(1,page);pageSize=Math.Clamp(pageSize,1,200);var q=db.StockTransactions.AsNoTracking().Include(x=>x.InventoryItem).AsQueryable();if(itemId.HasValue)q=q.Where(x=>x.InventoryItemId==itemId);var total=await q.CountAsync();var rows=await q.OrderByDescending(x=>x.CreatedAtUtc).Skip((page-1)*pageSize).Take(pageSize).ToListAsync();return Ok(new{items=rows,total,page,pageSize}); }
    public sealed record MovementInput(Guid InventoryItemId,string Type,int Quantity,string? Reference,string? Notes);
    [HttpPost("transactions"), RequirePermission("Inventory.AdjustStock")]
    public async Task<IActionResult> AddTransaction(MovementInput input) {
        var allowed=new[]{"StockIn"}; if(!allowed.Contains(input.Type))return Conflict(new{message="Corrections, damage, repairs and loss must be submitted through /api/inventory-workflows/adjustments and approved by a different authorized user. Use purchase-order receiving for supplier purchases."});if(input.Quantity<1)return BadRequest(new{message="Quantity must be at least 1."});
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);var item=await db.InventoryItems.FirstOrDefaultAsync(x=>x.Id==input.InventoryItemId&&x.ArchivedAtUtc==null);if(item is null)return NotFound(new{message="Inventory item not found."});
        item.QuantityTotal=checked(item.QuantityTotal+input.Quantity);
        item.UpdatedAtUtc=DateTime.UtcNow;var row=new StockTransaction{InventoryItemId=item.Id,Type=input.Type,Quantity=input.Quantity,Reference=input.Reference,Notes=input.Notes,CreatedByUserId=UserId};db.StockTransactions.Add(row);await db.SaveChangesAsync();await tx.CommitAsync();return Ok(new{transaction=row,item});
    }

    // Event availability and explicit reservation. Only confirmed bookings can reserve inventory.
    [HttpGet("availability"), RequirePermission("Inventory.View")]
    public async Task<IActionResult> Availability([FromQuery] DateTime startUtc,[FromQuery] DateTime endUtc) { if(endUtc<=startUtc)return BadRequest(new{message="End date must be after start date."});var items=await db.InventoryItems.AsNoTracking().Where(x=>x.IsActive&&x.ArchivedAtUtc==null).OrderBy(x=>x.Category).ThenBy(x=>x.Name).ToListAsync();var reservations=await db.BookingInventoryReservations.AsNoTracking().Where(r=>r.ReleasedAtUtc==null&&r.EventStartUtc<endUtc&&r.EventEndUtc>startUtc).ToListAsync();var result=items.Select(i=>new{item=i,reserved=reservations.Where(r=>r.InventoryItemId==i.Id).Sum(r=>r.Quantity),available=Math.Max(0,i.QuantityTotal-i.QuantityDamaged-reservations.Where(r=>r.InventoryItemId==i.Id).Sum(r=>r.Quantity))});return Ok(result); }
    public sealed record ReservationInput(Guid BookingId,Guid InventoryItemId,int Quantity,DateTime EventStartUtc,DateTime EventEndUtc);
    [HttpPost("reservations"), RequirePermission("Bookings.Update")]
    public async Task<IActionResult> Reserve(ReservationInput input) {
        if(input.Quantity<1||input.EventEndUtc<=input.EventStartUtc)return BadRequest(new{message="A positive quantity and valid event date range are required."});await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        var booking=await db.Bookings.FirstOrDefaultAsync(x=>x.Id==input.BookingId);if(booking is null)return NotFound(new{message="Booking not found."});if(!string.Equals(booking.Status,"Confirmed",StringComparison.OrdinalIgnoreCase))return Conflict(new{message="Only confirmed bookings may reserve stock. Enquiries and drafts do not reserve inventory."});
        var item=await db.InventoryItems.FirstOrDefaultAsync(x=>x.Id==input.InventoryItemId&&x.IsActive&&x.ArchivedAtUtc==null);if(item is null)return NotFound(new{message="Active inventory item not found."});
        var active=await db.BookingInventoryReservations.Where(r=>r.InventoryItemId==item.Id&&r.ReleasedAtUtc==null&&r.EventStartUtc<input.EventEndUtc&&r.EventEndUtc>input.EventStartUtc&&r.BookingId!=booking.Id).SumAsync(r=>(int?)r.Quantity)??0;
        var existing=await db.BookingInventoryReservations.FirstOrDefaultAsync(r=>r.BookingId==booking.Id&&r.InventoryItemId==item.Id);var available=item.QuantityTotal-item.QuantityDamaged-active;if(input.Quantity>available)return Conflict(new{message=$"Only {Math.Max(0,available)} {item.Unit} are available for these dates."});
        if(existing is null){existing=new BookingInventoryReservation{BookingId=booking.Id,InventoryItemId=item.Id,Quantity=input.Quantity,EventStartUtc=input.EventStartUtc,EventEndUtc=input.EventEndUtc,CreatedByUserId=UserId};db.BookingInventoryReservations.Add(existing);}else{existing.Quantity=input.Quantity;existing.EventStartUtc=input.EventStartUtc;existing.EventEndUtc=input.EventEndUtc;existing.ReleasedAtUtc=null;existing.CreatedByUserId=UserId;}
        await db.SaveChangesAsync();await tx.CommitAsync();return Ok(existing);
    }
    [HttpPost("reservations/{id:guid}/release"), RequirePermission("Bookings.Update")]
    public async Task<IActionResult> ReleaseReservation(Guid id) { var r=await db.BookingInventoryReservations.FirstOrDefaultAsync(x=>x.Id==id&&x.ReleasedAtUtc==null);if(r is null)return NotFound();r.ReleasedAtUtc=DateTime.UtcNow;await db.SaveChangesAsync();return Ok(r); }

    // Return inspection. Damaged returned units remain owned but unavailable; missing units reduce owned stock.
    public sealed record InspectionInput(Guid InventoryItemId,Guid? BookingId,int QuantityExpected,int QuantityReturned,int QuantityDamaged,string? Notes);
    [HttpGet("inspections"), RequirePermission("Inventory.View")]
    public async Task<IActionResult> Inspections() => Ok(await db.InventoryInspections.AsNoTracking().Include(x=>x.InventoryItem).OrderByDescending(x=>x.InspectedAtUtc).Take(300).ToListAsync());
    [HttpPost("inspections"), RequirePermission("Inventory.AdjustStock")]
    public async Task<IActionResult> Inspect(InspectionInput input) { if(input.QuantityExpected<0||input.QuantityReturned<0||input.QuantityDamaged<0||input.QuantityDamaged>input.QuantityReturned||input.QuantityReturned>input.QuantityExpected)return BadRequest(new{message="Check expected, returned and damaged quantities."});var item=await db.InventoryItems.FirstOrDefaultAsync(x=>x.Id==input.InventoryItemId&&x.ArchivedAtUtc==null);if(item is null)return NotFound();var missing=input.QuantityExpected-input.QuantityReturned;if(missing>item.QuantityTotal-item.QuantityDamaged)return Conflict(new{message="Missing quantity exceeds usable owned stock."});item.QuantityTotal-=missing;item.QuantityDamaged+=input.QuantityDamaged;item.UpdatedAtUtc=DateTime.UtcNow;var row=new InventoryInspection{InventoryItemId=item.Id,BookingId=input.BookingId,QuantityExpected=input.QuantityExpected,QuantityReturned=input.QuantityReturned,QuantityDamaged=input.QuantityDamaged,QuantityMissing=missing,Notes=input.Notes,InspectedByUserId=UserId};db.InventoryInspections.Add(row);db.StockTransactions.Add(new StockTransaction{InventoryItemId=item.Id,Type="ReturnInspection",Quantity=input.QuantityReturned,BookingId=input.BookingId,Notes=$"Returned {input.QuantityReturned}; damaged {input.QuantityDamaged}; missing {missing}. {input.Notes}",CreatedByUserId=UserId});await db.SaveChangesAsync();return Ok(row); }

    // Maintenance work orders
    public sealed record MaintenanceInput(Guid InventoryItemId,int Quantity,string Issue,decimal Cost,string? Notes);
    [HttpGet("maintenance"), RequirePermission("Inventory.View")]
    public async Task<IActionResult> Maintenance() => Ok(await db.MaintenanceRecords.AsNoTracking().Include(x=>x.InventoryItem).OrderByDescending(x=>x.CreatedAtUtc).Take(300).ToListAsync());
    [HttpPost("maintenance"), RequirePermission("Maintenance.Manage")]
    public async Task<IActionResult> AddMaintenance(MaintenanceInput input) { if(input.Quantity<1||input.Cost<0||string.IsNullOrWhiteSpace(input.Issue))return BadRequest(new{message="Issue, positive quantity and non-negative cost are required."});var item=await db.InventoryItems.FirstOrDefaultAsync(x=>x.Id==input.InventoryItemId&&x.ArchivedAtUtc==null);if(item is null)return NotFound();if(input.Quantity>item.QuantityTotal-item.QuantityDamaged)return Conflict(new{message="Maintenance quantity exceeds usable stock."});item.QuantityDamaged+=input.Quantity;item.Condition="Under Maintenance";item.UpdatedAtUtc=DateTime.UtcNow;var row=new MaintenanceRecord{InventoryItemId=item.Id,Quantity=input.Quantity,Issue=input.Issue.Trim(),Cost=input.Cost,Notes=input.Notes,CreatedByUserId=UserId};db.MaintenanceRecords.Add(row);db.StockTransactions.Add(new StockTransaction{InventoryItemId=item.Id,Type="SentToMaintenance",Quantity=input.Quantity,Notes=input.Issue,CreatedByUserId=UserId});await db.SaveChangesAsync();return Ok(row); }
    [HttpPost("maintenance/{id:guid}/complete"), RequirePermission("Maintenance.Manage")]
    public async Task<IActionResult> CompleteMaintenance(Guid id) { var row=await db.MaintenanceRecords.Include(x=>x.InventoryItem).FirstOrDefaultAsync(x=>x.Id==id);if(row is null)return NotFound();if(row.Status=="Completed")return Conflict(new{message="Maintenance already completed."});var item=row.InventoryItem!;if(row.Quantity>item.QuantityDamaged)return Conflict(new{message="Damaged stock changed since this maintenance was opened; reconcile stock before completing."});item.QuantityDamaged-=row.Quantity;if(item.QuantityDamaged==0)item.Condition="Good";else item.Condition="Needs Repair";item.UpdatedAtUtc=DateTime.UtcNow;row.Status="Completed";row.CompletedAtUtc=DateTime.UtcNow;db.StockTransactions.Add(new StockTransaction{InventoryItemId=item.Id,Type="MaintenanceCompleted",Quantity=row.Quantity,Notes=row.Issue,CreatedByUserId=UserId});await db.SaveChangesAsync();return Ok(row); }

    // Reusable service packages: catering, decoration, labour, lighting, sound and delivery packages.
    public sealed record PackageInput(string Name,string Category,string? Description,decimal Price,string PriceUnit,bool IsActive=true);
    [HttpGet("service-packages"), RequirePermission("Services.View")]
    public async Task<IActionResult> Packages([FromQuery] bool includeInactive=false) { var q=db.ServicePackages.AsNoTracking().AsQueryable();if(!includeInactive)q=q.Where(x=>x.IsActive);return Ok(await q.OrderBy(x=>x.Category).ThenBy(x=>x.Name).ToListAsync()); }
    [HttpPost("service-packages"), RequirePermission("Services.Manage")]
    public async Task<IActionResult> AddPackage(PackageInput input) { if(string.IsNullOrWhiteSpace(input.Name)||string.IsNullOrWhiteSpace(input.Category)||input.Price<0)return BadRequest(new{message="Package name, category and non-negative price are required."});var x=new ServicePackage{Name=input.Name.Trim(),Category=input.Category.Trim(),Description=input.Description,Price=input.Price,PriceUnit=input.PriceUnit,IsActive=input.IsActive};db.ServicePackages.Add(x);await db.SaveChangesAsync();return Created($"/api/inventory-operations/service-packages/{x.Id}",x); }
    [HttpPut("service-packages/{id:guid}"), RequirePermission("Services.Manage")]
    public async Task<IActionResult> UpdatePackage(Guid id,PackageInput input) { var x=await db.ServicePackages.FindAsync(id);if(x is null)return NotFound();if(string.IsNullOrWhiteSpace(input.Name)||input.Price<0)return BadRequest(new{message="Name and non-negative price are required."});x.Name=input.Name.Trim();x.Category=input.Category.Trim();x.Description=input.Description;x.Price=input.Price;x.PriceUnit=input.PriceUnit;x.IsActive=input.IsActive;x.UpdatedAtUtc=DateTime.UtcNow;await db.SaveChangesAsync();return Ok(x); }
}
