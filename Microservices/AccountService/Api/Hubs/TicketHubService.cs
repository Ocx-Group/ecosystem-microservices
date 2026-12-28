using Ecosystem.AccountService.Application.Commands.Ticket;
using Ecosystem.AccountService.Application.Queries.Ticket;
using Ecosystem.AccountService.Domain.Interfaces;
using Ecosystem.Infra.IoC.MultiTenancy;
using MediatR;
using Microsoft.AspNetCore.SignalR;

namespace Ecosystem.AccountService.Api.Hubs;

/// <summary>
/// Ticket chat. The gateway validates the session when the connection opens and says whose it is, in the
/// headers that last as long as the connection. Affiliates only reach their own tickets, and nobody the
/// ones of another brand.
/// </summary>
public class TicketHubService(IMediator mediator, ITicketRepository tickets, ILogger<TicketHubService> logger) : Hub
{
    public async Task CreateTicket(CreateTicketCommand command, int brandId)
    {
        UseBrand(brandId);
        RequireAccount(command.AffiliateId);
        var result = await mediator.Send(command);
        await Clients.Caller.SendAsync("TicketCreated", result);
    }

    public async Task GetAllTicketsByAffiliateId(int affiliateId, int brandId)
    {
        UseBrand(brandId);
        RequireAccount(affiliateId);
        var result = await mediator.Send(new GetAllTicketsByAffiliateIdQuery(affiliateId));
        var ordered = result.OrderByDescending(x => x.CreatedAt).ToList();
        await Clients.Caller.SendAsync("ReceiveTickets", ordered);
    }

    public async Task JoinTicketRoom(int ticketId)
    {
        await RequireTicketAsync(ticketId);
        await Groups.AddToGroupAsync(Context.ConnectionId, $"Ticket-{ticketId}");
    }

    public async Task LeaveTicketRoom(int ticketId)
    {
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"Ticket-{ticketId}");
    }

    public async Task SendMessageToTicket(SendTicketMessageCommand command)
    {
        await RequireTicketAsync(command.TicketId);
        RequireAccount(command.UserId);
        await mediator.Send(command);
        await Clients.Group($"Ticket-{command.TicketId}").SendAsync("ReceiveMessage", command);
    }

    public async Task GetAllTickets(int brandId)
    {
        UseBrand(brandId);
        RequireAccount(null);
        var result = await mediator.Send(new GetAllTicketsQuery(brandId));
        await Clients.Caller.SendAsync("ReceiveTicketsForAdmin", result);
    }

    public async Task DeleteTickets(List<int> ticketIds)
    {
        foreach (var ticketId in ticketIds) await RequireTicketAsync(ticketId);
        var result = await mediator.Send(new DeleteTicketsCommand(ticketIds));
        await Clients.Caller.SendAsync("DeleteTicketResponse", result);
    }

    public async Task GetTicketById(int ticketId)
    {
        await RequireTicketAsync(ticketId);
        var result = await mediator.Send(new GetTicketByIdQuery(ticketId));
        await Clients.Caller.SendAsync("GetTicketById", result);
    }

    public async Task GetTicketSummariesByAffiliateId(int affiliateId, int brandId)
    {
        UseBrand(brandId);
        RequireAccount(affiliateId);
        var result = await mediator.Send(new GetTicketSummariesByAffiliateIdQuery(affiliateId, brandId));
        await Clients.Caller.SendAsync("ReceiveTicketSummaries", result);
    }

    public async Task MarkTicketMessagesAsRead(int ticketId, int brandId)
    {
        UseBrand(brandId);
        await RequireTicketAsync(ticketId);
        var success = await mediator.Send(new MarkTicketMessagesAsReadCommand(ticketId));
        if (success)
            await Clients.Caller.SendAsync("MessagesMarkedAsRead", ticketId);
    }

    public async Task GetAllTicketSummaries(int brandId)
    {
        UseBrand(brandId);
        RequireAccount(null);
        var result = await mediator.Send(new GetAllTicketSummariesQuery(brandId));
        await Clients.Caller.SendAsync("ReceiveTicketSummaries", result);
    }

    /// <summary>TenantResolutionMiddleware leaves the hubs out, so the brand is set here for what runs next.</summary>
    private void UseBrand(long brandId)
    {
        RequireBrand(brandId);
        Context.GetHttpContext()!.Items["tenantId"] = brandId;
    }

    private void RequireBrand(long brandId)
    {
        var sessionBrand = Context.GetHttpContext()!.Request.Headers["X-Session-Brand"].ToString();
        if (sessionBrand.Length > 0 && sessionBrand != brandId.ToString()) throw Refused();
    }

    /// <param name="accountId">Null for what only the administration sees.</param>
    private void RequireAccount(long? accountId)
    {
        if (!HttpContextSessionAccount.CanUse(Context.GetHttpContext(), accountId, logger)) throw Refused();
    }

    private async Task RequireTicketAsync(int ticketId)
    {
        var ticket = await tickets.FindTicket(ticketId);
        if (ticket is not null) RequireBrand(ticket.BrandId);
        RequireAccount(ticket?.AffiliateId);
    }

    private static HubException Refused() => new("Tu cuenta no tiene permiso para esta operación.");
}
