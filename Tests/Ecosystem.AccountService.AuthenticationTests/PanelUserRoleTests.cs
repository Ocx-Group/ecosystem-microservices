using Ecosystem.AccountService.Domain.Models;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Ecosystem.AccountService.AuthenticationTests;

/// <summary>
/// Panel users edit their own data, but only administrators decide the role of anyone and who is active. The
/// gateway leaves only their own user within reach of the rest.
/// </summary>
public sealed class PanelUserRoleTests : IAsyncLifetime
{
    private const int AdministratorRole = 1;
    private const int LimitedRole = 2;
    private const int LimitedUser = 5;

    private readonly AccountApi _api = new();

    public async Task InitializeAsync()
    {
        await _api.InitializeAsync();
        AddUser(LimitedUser, "luis", LimitedRole, "subAdministrador");
        AddUser(6, "sin-rol", 0, null);
        AddUser(7, "raiz", 3, "SUPER_ADMIN");
        AddUser(8, "soporte", 4, "Soporte");
    }

    public Task DisposeAsync() => _api.DisposeAsync();

    [Theory]
    [InlineData(LimitedUser)]
    [InlineData(6)]
    [InlineData(8)]
    public async Task OwnProfile_IsSavedWithoutTouchingTheRoleNorTheStatus(int user)
    {
        var role = Stored(user).RolId;

        // The profile sends back everything the panel knows about the user.
        var answer = await UpdateAsync(user, askedBy: user, new
        {
            id = user, rol_id = AdministratorRole, user_name = "otro", name = "Luisa", last_name = "Paz",
            email = "luisa@example.com", phone = "555", address = "Calle 2", observation = "x", status = false,
        });

        Assert.True((bool)answer["success"]!);
        Assert.Equal((role, (bool?)true), (Stored(user).RolId, Stored(user).Status));
        Assert.Equal(("otro", "Luisa", "luisa@example.com", "555"),
            (Stored(user).Username, Stored(user).Name, Stored(user).Email, Stored(user).Phone));
        Assert.Equal(role, (int)answer["data"]!["rol_id"]!);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    public async Task Administrators_ChangeTheRoleAndTheStatus(int administrator)
    {
        await UpdateAsync(LimitedUser, administrator, new { rol_id = AdministratorRole, status = false });

        Assert.Equal((AdministratorRole, (bool?)false), (Stored(LimitedUser).RolId, Stored(LimitedUser).Status));
    }

    [Fact]
    public async Task Administrators_ChangeTheirOwnToo()
    {
        await UpdateAsync(1, askedBy: 1, new { rol_id = LimitedRole });

        Assert.Equal(LimitedRole, Stored(1).RolId);
    }

    /// <summary>Deleted, or of another brand.</summary>
    [Fact]
    public async Task UserThatDoesNotExist_ChangesNoRole()
    {
        await UpdateAsync(LimitedUser, askedBy: 999, new { rol_id = AdministratorRole });

        Assert.Equal(LimitedRole, Stored(LimitedUser).RolId);
    }

    /// <summary>What the gateway compares with the role the session was opened with.</summary>
    [Theory]
    [InlineData("admin", 1, "Administrador")]
    [InlineData("admin", LimitedUser, "subAdministrador")]
    [InlineData("admin", 6, "")]
    [InlineData("admin", 999, null)]
    [InlineData("affiliate", 9, null)]
    public async Task StateOfTheSessions_SaysTheRole(string tokenType, int account, string? role)
    {
        var state = JObject.Parse(await _api.Client.GetStringAsync(
            $"/internal/sessions/{tokenType}/{account}?brandId={AccountApi.BrandId}"));

        Assert.Equal(role, (string?)state["role"]);
        Assert.True(state.ContainsKey("role"));
    }

    private User Stored(int id) => _api.Users.Rows.Single(row => row.Id == id);

    private void AddUser(int id, string userName, int roleId, string? role) => _api.Users.Rows.Add(new User
    {
        Id = id, Username = userName, Email = $"{userName}@example.com", BrandId = AccountApi.BrandId, Status = true,
        RolId = roleId, Rol = role is null ? null! : new Role { Id = roleId, Name = role },
    });

    private Task<JObject> UpdateAsync(int user, int askedBy, object changes)
        => _api.SendAsync("PUT", $"user/{user}", changes, panelUser: askedBy);
}
