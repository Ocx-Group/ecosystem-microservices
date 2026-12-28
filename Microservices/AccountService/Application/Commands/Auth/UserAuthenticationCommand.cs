using Ecosystem.AccountService.Application.DTOs.Auth;
using MediatR;
using Newtonsoft.Json;

namespace Ecosystem.AccountService.Application.Commands.Auth;

public record UserAuthenticationCommand(
    string UserName,
    string Password,
    string? BrowserInfo,
    string? OperatingSystem,
    string? IpAddress
) : IRequest<AuthResultDto>
{
    /// <summary>Address the network reports, unlike <see cref="IpAddress"/>, which the page fills in.</summary>
    [JsonIgnore] public string? CallerAddress { get; init; }
}
