using Newtonsoft.Json;

namespace Ecosystem.AccountService.Application.DTOs;

/// <summary>What the reset screen needs to know about a valid link.</summary>
public record PasswordResetLinkDto(
    [property: JsonProperty("user_name")] string UserName,
    [property: JsonProperty("updated_at")] DateTime UpdatedAt);
