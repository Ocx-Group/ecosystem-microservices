using Newtonsoft.Json;

namespace Ecosystem.AccountService.Application.DTOs;

/// <summary>
/// What anyone may see of an affiliate: the invitation pages show it before signing up, and "Mi red"
/// when looking someone up. Only the fields those pages use.
/// </summary>
public class AffiliatePublicProfileDto(UsersAffiliatesDto affiliate)
{
    [JsonProperty("id")] public int Id { get; } = affiliate.Id;
    [JsonProperty("user_name")] public string UserName { get; } = affiliate.UserName;
    [JsonProperty("name")] public string? Name { get; } = affiliate.Name;
    [JsonProperty("last_name")] public string? LastName { get; } = affiliate.LastName;
    [JsonProperty("phone")] public string? Phone { get; } = affiliate.Phone;
    [JsonProperty("image_profile_url")] public string? ImageProfileUrl { get; } = affiliate.ImageProfileUrl;
    [JsonProperty("side")] public byte Side { get; } = affiliate.Side;
    [JsonProperty("status")] public byte Status { get; } = affiliate.Status;
    [JsonProperty("activation_date")] public DateTime? ActivationDate { get; } = affiliate.ActivationDate;
    [JsonProperty("external_grading_before_id")] public int? ExternalGradingIdBefore { get; } = affiliate.ExternalGradingIdBefore;
}
