using Ecosystem.AccountService.Domain.Models;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Ecosystem.AccountService.AuthenticationTests;

/// <summary>
/// The ticket chat, called as the webs call it. The headers are the ones the gateway sends once it has
/// validated the session. Maria is the affiliate 9 of the brand 7.
/// </summary>
public sealed class TicketChatTests : IAsyncLifetime
{
    private const int Own = 1;
    private const int OfSomeoneElse = 2;
    private const int OfAnotherBrand = 3;
    private const int Brand = AccountApi.BrandId;

    private static readonly (string, string)[] Affiliate = [("X-Session-Account", "9"), ("X-Session-Brand", "7")];
    private static readonly (string, string)[] Administrator = [("X-Session-Brand", "7")];

    /// <summary>While sessions are not enforced, with and without one.</summary>
    private static readonly (string, string)[] Observed = [("X-Session-Account-Observed", "9")];
    private static readonly (string, string)[] NoSession = [];

    private readonly AccountApi _api = new();
    private readonly List<HubConnection> _connections = [];

    public async Task InitializeAsync()
    {
        await _api.InitializeAsync();
        _api.Tickets.AddRange([NewTicket(Own, 9, 7), NewTicket(OfSomeoneElse, 10, 7), NewTicket(OfAnotherBrand, 9, 8)]);
        _api.TicketMessages.AddRange([NewMessage(Own), NewMessage(OfSomeoneElse)]);
    }

    public async Task DisposeAsync()
    {
        foreach (var connection in _connections) await connection.DisposeAsync();
        await _api.DisposeAsync();
    }

    public static TheoryData<string> OwnActions => new()
    {
        "create", "list", "summaries", "open", "join", "write", "read", "delete",
    };

    [Theory]
    [MemberData(nameof(OwnActions))]
    public async Task Affiliate_UsesTheirTickets(string action)
        => await ActAsync(await ConnectAsync(Affiliate), action, account: 9, ticket: Own);

    [Theory]
    [MemberData(nameof(OwnActions))]
    public async Task Affiliate_DoesNotReachTheTicketsOfSomeoneElse(string action)
    {
        await AssertRefusedAsync(await ConnectAsync(Affiliate), action, account: 10, ticket: OfSomeoneElse);
        // A ticket that does not exist looks the same.
        if (action is "open" or "join" or "write" or "read" or "delete")
            await AssertRefusedAsync(await ConnectAsync(Affiliate), action, account: 9, ticket: 99);
    }

    [Theory]
    [InlineData("all")]
    [InlineData("all summaries")]
    public async Task Affiliate_DoesNotSeeTheListsOfTheAdministration(string action)
        => await AssertRefusedAsync(await ConnectAsync(Affiliate), action, account: 9, ticket: Own);

    [Fact]
    public async Task Affiliate_DoesNotWriteInTheNameOfSomeoneElse()
        => await AssertRefusedAsync(await ConnectAsync(Affiliate), "write", account: 1, ticket: Own);

    /// <summary>One ticket of someone else among their own is enough to delete none.</summary>
    [Fact]
    public async Task Affiliate_DeletesAllOrNothing()
    {
        var chat = await ConnectAsync(Affiliate);

        await Assert.ThrowsAsync<HubException>(() => chat.InvokeAsync("DeleteTickets", new[] { Own, OfSomeoneElse }));

        Assert.Equal(3, _api.Tickets.Count);
    }

    [Theory]
    [MemberData(nameof(OwnActions))]
    [InlineData("all")]
    [InlineData("all summaries")]
    public async Task Administration_UsesEveryTicketOfItsBrand(string action)
        => await ActAsync(await ConnectAsync(Administrator), action, account: 10, ticket: OfSomeoneElse);

    [Theory]
    [MemberData(nameof(OwnActions))]
    [InlineData("all")]
    [InlineData("all summaries")]
    public async Task Nobody_ReachesTheTicketsOfAnotherBrand(string action)
    {
        foreach (var session in new[] { Affiliate, Administrator })
            await AssertRefusedAsync(await ConnectAsync(session), action, account: 9, ticket: OfAnotherBrand, brand: 8);
    }

    /// <summary>Nothing may stop working while the webs are being updated.</summary>
    [Theory]
    [MemberData(nameof(OwnActions))]
    [InlineData("all")]
    [InlineData("all summaries")]
    public async Task WhileSessionsAreNotEnforced_EverythingKeepsWorking(string action)
    {
        foreach (var session in new[] { NoSession, Observed })
        {
            await ActAsync(await ConnectAsync(session), action, account: 10, ticket: OfSomeoneElse);
            if (action == "delete") _api.Tickets.Add(NewTicket(OfSomeoneElse, 10, 7));
        }
    }

    [Fact]
    public async Task Message_ReachesWhoeverHasTheTicketOpen()
    {
        var (affiliate, administrator) = (await ConnectAsync(Affiliate), await ConnectAsync(Administrator));
        var received = Next(administrator, "ReceiveMessage");
        await administrator.InvokeAsync("JoinTicketRoom", Own);

        await affiliate.InvokeAsync("SendMessageToTicket", Message(Own, 9));

        Assert.Equal("hola", (await received)["messageContent"]);
    }

    /// <summary>Does it as the webs do, and checks the answer they wait for.</summary>
    private async Task ActAsync(HubConnection chat, string action, int account, int ticket, int brand = Brand)
    {
        switch (action)
        {
            case "create":
                var created = Next(chat, "TicketCreated");
                await chat.InvokeAsync("CreateTicket", new { affiliateId = account, categoryId = 1, subject = "x", description = "x" }, brand);
                Assert.Equal(account, (await created)["affiliateId"]);
                Assert.Equal((account, brand), (_api.Tickets.Last().AffiliateId, _api.Tickets.Last().BrandId));
                break;
            case "list":
                var tickets = Next(chat, "ReceiveTickets");
                await chat.InvokeAsync("GetAllTicketsByAffiliateId", account, brand);
                Assert.Equal([ticket], (await tickets).Select(row => (int)row["id"]!));
                break;
            case "summaries":
                var summaries = Next(chat, "ReceiveTicketSummaries");
                await chat.InvokeAsync("GetTicketSummariesByAffiliateId", account, brand);
                Assert.Equal([ticket], (await summaries).Select(row => (int)row["ticketId"]!));
                break;
            case "open":
                var opened = Next(chat, "GetTicketById");
                await chat.InvokeAsync("GetTicketById", ticket);
                Assert.Equal(ticket, (await opened)["id"]);
                break;
            case "join":
                await chat.InvokeAsync("JoinTicketRoom", ticket);
                await chat.InvokeAsync("LeaveTicketRoom", ticket);
                break;
            case "write":
                await chat.InvokeAsync("SendMessageToTicket", Message(ticket, account));
                Assert.Equal((ticket, account), (_api.TicketMessages.Last().TicketId, _api.TicketMessages.Last().UserId));
                break;
            case "read":
                var read = Next(chat, "MessagesMarkedAsRead");
                await chat.InvokeAsync("MarkTicketMessagesAsRead", ticket, brand);
                Assert.Equal(ticket, await read);
                break;
            case "delete":
                await chat.InvokeAsync("DeleteTickets", new[] { ticket });
                Assert.DoesNotContain(_api.Tickets, row => row.Id == ticket);
                break;
            case "all":
                var all = Next(chat, "ReceiveTicketsForAdmin");
                await chat.InvokeAsync("GetAllTickets", brand);
                Assert.Equal([Own, OfSomeoneElse], (await all).Select(row => (int)row["id"]!).Order());
                break;
            case "all summaries":
                var everyone = Next(chat, "ReceiveTicketSummaries");
                await chat.InvokeAsync("GetAllTicketSummaries", brand);
                Assert.Equal([Own, OfSomeoneElse], (await everyone).Select(row => (int)row["ticketId"]!).Order());
                break;
        }
    }

    private async Task AssertRefusedAsync(HubConnection chat, string action, int account, int ticket, int brand = Brand)
    {
        var answers = 0;
        foreach (var name in (string[])["TicketCreated", "ReceiveTickets", "ReceiveTicketsForAdmin", "ReceiveTicketSummaries", "GetTicketById"])
            chat.On<object>(name, _ => { answers++; });
        var before = (_api.Tickets.Count, _api.TicketMessages.Count, _api.TicketMessages.Count(message => message.IsRead));

        var refusal = await Assert.ThrowsAsync<HubException>(() => ActAsync(chat, action, account, ticket, brand));

        Assert.EndsWith("Tu cuenta no tiene permiso para esta operación.", refusal.Message);
        Assert.Equal(0, answers);
        Assert.Equal(before,
            (_api.Tickets.Count, _api.TicketMessages.Count, _api.TicketMessages.Count(message => message.IsRead)));
    }

    private static async Task<JToken> Next(HubConnection chat, string name)
    {
        var answer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        chat.On<System.Text.Json.JsonElement>(name, value => answer.TrySetResult(value.GetRawText()));
        return JToken.Parse(await answer.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    private async Task<HubConnection> ConnectAsync((string Name, string Value)[] headers)
    {
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(_api.Client.BaseAddress!, "/hubs/tickets"), options =>
            {
                options.SkipNegotiation = true;
                options.Transports = HttpTransportType.WebSockets;
                foreach (var (name, value) in headers) options.Headers[name] = value;
            })
            .Build();
        _connections.Add(connection);
        await connection.StartAsync();
        return connection;
    }

    private static object Message(int ticket, int user)
        => new { ticketId = ticket, userId = user, messageContent = "hola", userName = "maria", imageProfileUrl = "" };

    private static Ticket NewTicket(int id, int affiliateId, int brandId) => new()
    {
        Id = id, AffiliateId = affiliateId, BrandId = brandId, Subject = "x", Description = "x", Status = true,
    };

    private static TicketMessage NewMessage(int ticketId) => new() { TicketId = ticketId, UserId = 1, MessageContent = "x" };
}
