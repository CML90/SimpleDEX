using FastEndpoints;
using Microsoft.EntityFrameworkCore;
using SimpleDEX.Data;
using SimpleDEX.Offchain.Models;

namespace SimpleDEX.Offchain.Endpoints;

public class GetOrderRequest
{
    public string OutRef { get; set; } = string.Empty;
}

public class GetOrder(SimpleDEXDbContext db) : Endpoint<GetOrderRequest, OrderDto>
{
    public override void Configure()
    {
        Get("/api/v1/orders/{OutRef}");
        AllowAnonymous();
    }

    public override async Task HandleAsync(GetOrderRequest req, CancellationToken ct)
    {
        var order = await db.OrderBook
            .AsNoTracking()
            .FirstOrDefaultAsync(o => o.OutputReference == req.OutRef, ct);

        if (order is null)
        {
            await Send.NotFoundAsync(ct);
            return;
        }

        await Send.ResponseAsync(new OrderDto(
            order.OutputReference,
            order.Destination,
            order.OfferSubject,
            order.AskSubject,
            order.AskAmount,
            order.Slot,
            order.Status.ToString(),
            order.SpentSlot
        ), cancellation: ct);
    }
}
