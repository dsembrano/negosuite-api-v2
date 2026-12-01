using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using negosuite_api.Contracts.Transactions;
using negosuite_api.Models;
using static negosuite_api.Services.AdministrationSupport;

namespace negosuite_api.Services;

public sealed partial class SalesWorkflowService
{
    public async Task<object> InvoiceFromOrder(User actor,int orderId,SalesOrderInvoiceWrite input,CancellationToken ct)
    {
        Require(input?.Kind is "SI" or "SR","Choose Charge Invoice or Cash Invoice.");
        Demand(actor,input.Kind,"canCreate");Demand(actor,"DR","canCreate");Demand(actor,"SO","canView","canCreate","canEdit");
        Require(Guid.TryParse(input.RequestKey,out _)&&input.Lines is {Count:>0}&&input.Lines.Count<=500&&input.Lines.All(l=>l!=null),"Supply a request key and 1 to 500 order lines.");
        Require(input.Lines.Select(l=>l.LineId).Distinct().Count()==input.Lines.Count,"Order lines cannot be repeated.");
        Date(input.ReferenceDate);
        var company=Company(actor);
        await using var tx=await LockCompanyAsync(db,company,ct);
        var hash=Hash(new{Operation="order-invoice",OrderId=orderId,Input=input});
        var order=await Find(actor,"SO",orderId,ct);
        var previous=await db.SalesWorkflowInvoices.AsNoTracking().SingleOrDefaultAsync(i=>i.UserConfigId==company&&i.RequestKey==input.RequestKey,ct);
        if(previous!=null)
        {
            Require(previous.RequestHash==hash,"Request key was used for another invoice.",409);
            return await OrderInvoiceResult(company,previous,ct);
        }
        await Available(actor,"SO",ct);
        Require(order.Status==1&&order.Version==input.Version,"Sales Order changed or is no longer posted. Reload it.",409);
        Require(order.ReferenceDate<=input.ReferenceDate,"Invoice and Delivery date cannot precede the Sales Order.");
        Require(!await db.SalesWorkflowDocuments.AnyAsync(d=>d.UserConfigId==company&&d.RequestKey==input.RequestKey,ct),"Request key was used for another document.",409);
        var consumed=await Consumed(company,"SO",orderId,ct);
        var deliveryInput=new SalesWorkflowWrite
        {
            RequestKey=input.RequestKey,ReferenceDate=input.ReferenceDate,CustomerId=order.CustomerId,
            SupplierId=order.SupplierId,InventoryLocationId=order.InventoryLocationId,PaymentTermId=order.PaymentTermId,
            Salesperson=order.Salesperson,PriceList=order.PriceList,DeliveryAddress=order.DeliveryAddress,
            ResponsibilityCenterEntry=order.ResponsibilityCenterEntry,Notes=order.Notes,IsTaxExclusive=order.IsTaxExclusive,
            HasItemLevelDiscount=order.HasItemLevelDiscount,DiscountMode=order.DiscountMode,DiscountValue=order.DiscountValue
        };
        foreach(var selection in input.Lines)
        {
            Quantity(selection.Quantity);
            var source=order.Lines.SingleOrDefault(l=>l.Id==selection.LineId);
            Require(source!=null,"Sales Order line not found.");
            Require(selection.Quantity<=source.Quantity-consumed.GetValueOrDefault(source.Id),"Quantity exceeds the remaining undelivered quantity. Invoice existing deliveries from their Delivery page.",409);
            deliveryInput.Lines.Add(new(){SourceDocumentId=order.Id,SourceLineId=source.Id,ItemId=source.ItemId,
                Description=source.Description,InventoryLocationId=source.InventoryLocationId,Quantity=selection.Quantity});
        }
        // Reuse server-owned source snapshots, stock validation, costing and journal posting.
        // None of these core methods commits independently; any failure rolls back the pair.
        var delivery=await SaveCore(actor,"DR",null,deliveryInput,ct);
        await PostCore(actor,"DR",delivery.Id,new(){Version=delivery.Version},ct);
        await InvoiceCore(actor,new()
        {
            RequestKey=input.RequestKey,Kind=input.Kind,ReferenceDate=input.ReferenceDate,DueDate=input.DueDate,EwtSelection=input.EwtSelection,
            PaymentModeId=input.PaymentModeId,DepositToAccountId=input.DepositToAccountId,
            Lines=delivery.Lines.Select(l=>new DeliveryInvoiceLineWrite{DeliveryId=delivery.Id,LineId=l.Id,Quantity=l.Quantity}).ToList()
        },ct,hash);
        var invoice=await db.SalesWorkflowInvoices.SingleAsync(i=>i.UserConfigId==company&&i.RequestKey==input.RequestKey,ct);
        var result=await OrderInvoiceResult(company,invoice,ct);
        await tx.CommitAsync(ct);
        return result;
    }

    async Task<object> OrderInvoiceResult(int company,SalesWorkflowInvoice invoice,CancellationToken ct)
    {
        var deliveryId=await db.DocumentRelationships.Where(r=>r.UserConfigId==company&&r.SourceDocumentType=="DR"&&r.TargetDocumentType==invoice.Kind&&r.TargetDocumentId==invoice.InvoiceId).Select(r=>r.SourceDocumentId).SingleAsync(ct);
        var delivery=await db.SalesWorkflowDocuments.AsNoTracking().SingleAsync(d=>d.UserConfigId==company&&d.Id==deliveryId,ct);
        var number=invoice.Kind=="SI"
            ?await db.SalesInvoices.Where(i=>i.UserConfigId==company&&i.Id==invoice.InvoiceId).Select(i=>i.InvoiceNo).SingleAsync(ct)
            :await db.SalesReceipts.Where(i=>i.UserConfigId==company&&i.Id==invoice.InvoiceId).Select(i=>i.ReceiptNo).SingleAsync(ct);
        return new{invoice.Kind,Id=invoice.InvoiceId,ReferenceNo=number,invoice.Status,invoice.Version,DeliveryId=delivery.Id,DeliveryReferenceNo=delivery.ReferenceNo,DeliveryStatus=delivery.Status};
    }
}
