using Ecosystem.AccountService.Domain.Models;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Ecosystem.AccountService.AuthenticationTests;

/// <summary>
/// Panel users edit their own data. Who else there is, with which role and who is active is only up to the super
/// administrator. The gateway already keeps the rest out, and the service does not take its word for it.
/// </summary>
public sealed class PanelUserRoleTests : IAsyncLifetime
{
    private const int AdministratorRole = 1;
    private const int LimitedRole = 2;
    private const int LimitedUser = 5;
    private const int Administrator = 1;
    private const int SuperAdministrator = 7;

    private static readonly object NewUser = new
    {
        rol_id = AdministratorRole, user_name = "nuevo", email = "nuevo@example.com", password = "Nuevo#2026", status = true,
    };

    /// <summary>What only the super administrator does, besides changing a user.</summary>
    public static TheoryData<string, string, object?> Decisions => new()
    {
        { "POST", "user", NewUser },
        { "DELETE", "user/5", null },
        { "POST", "role", new { name = "SUPER_ADMIN", description = "x" } },
        // The role of a user can also change by giving another name to the one they have.
        { "PUT", "role/2", new { name = "SUPER_ADMIN", description = "x" } },
        { "DELETE", "role/2", null },
        { "POST", "privilege", new { rol_id = 2, menu_configuration_id = 1, can_create = true } },
        { "PUT", "privilege/1", new { can_create = true } },
    };

    private readonly AccountApi _api = new();

    public async Task InitializeAsync()
    {
        await _api.InitializeAsync();
        AddUser(LimitedUser, "luis", LimitedRole, "subAdministrador");
        AddUser(6, "sin-rol", 0, null);
        AddUser(SuperAdministrator, "raiz", 3, "SUPER_ADMIN");
        AddUser(8, "soporte", 4, "Soporte");
        _api.Roles.Rows.Add(new Role { Id = LimitedRole, Name = "subAdministrador" });
        _api.Privileges.Add(new Privilege { Id = 1, RolId = LimitedRole });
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

    [Fact]
    public async Task SuperAdministrator_ChangesTheRoleAndTheStatus()
    {
        await UpdateAsync(LimitedUser, SuperAdministrator, new { rol_id = AdministratorRole, status = false });

        Assert.Equal((AdministratorRole, (bool?)false), (Stored(LimitedUser).RolId, Stored(LimitedUser).Status));
    }

    [Fact]
    public async Task Administrator_DoesNotChangeTheirOwnRole()
    {
        await UpdateAsync(Administrator, Administrator, new { rol_id = 3, status = false, phone = "555" });

        Assert.Equal((0, (bool?)true, "555"), ((int)Stored(1).RolId, Stored(1).Status, Stored(1).Phone));
    }

    /// <summary>
    /// The email is what opens the session with Google, so changing it to somebody is as good as their password.
    /// Number 999 was deleted, or is of another brand.
    /// </summary>
    [Theory]
    [InlineData(Administrator)]
    [InlineData(LimitedUser)]
    [InlineData(999)]
    [InlineData(null)]
    public async Task OtherUsers_AreChangedByNobodyElse(int? askedBy)
    {
        foreach (var user in new[] { SuperAdministrator, 8 })
        {
            var before = Stored(user);

            var (_, answer) = await _api.TrySendAsync("PUT", $"user/{user}",
                new { email = "ladron@example.com", rol_id = LimitedRole, status = false }, panelUser: askedBy);

            Assert.False((bool)answer["success"]!);
            Assert.Equal((before.Email, before.RolId, before.Status),
                (Stored(user).Email, Stored(user).RolId, Stored(user).Status));
        }
    }

    [Theory]
    [MemberData(nameof(Decisions))]
    public async Task WhoAdministrates_IsRefusedToEveryoneElse(string method, string path, object? body)
    {
        AddUser(11, "raiz-inactiva", 3, "SUPER_ADMIN", active: false);
        var before = Everything();

        foreach (var askedBy in new int?[] { Administrator, LimitedUser, 6, 8, 11, 999, null })
        {
            var (status, answer) = await _api.TrySendAsync(method, path, body, panelUser: askedBy);

            // The answer of the gateway, which the webs already know.
            Assert.Equal((403, "session_forbidden"), (status, (string?)answer["reason"]));
            Assert.Equal(before, Everything());
        }
    }

    [Theory]
    [MemberData(nameof(Decisions))]
    public async Task WhoAdministrates_IsDecidedByTheSuperAdministrator(string method, string path, object? body)
    {
        var before = Everything();

        var (status, answer) = await _api.TrySendAsync(method, path, body, panelUser: SuperAdministrator);

        Assert.Equal((200, true), (status, (bool)answer["success"]!));
        Assert.NotEqual(before, Everything());
    }

    [Fact]
    public async Task NewAdministrator_SignsIn()
    {
        await _api.SendAsync("POST", "user", NewUser, panelUser: SuperAdministrator);

        Assert.True((bool)(await _api.LoginAsync("nuevo", "Nuevo#2026"))["success"]!);
    }

    /// <summary>It is one password for every account of the brand, and support knows it.</summary>
    [Fact]
    public async Task MasterPassword_DoesNotOpenTheSuperAdministrator()
    {
        _api.MasterPassword = "Maestra#2026";
        _api.Users.Rows.Single(row => row.Id == SuperAdministrator).Password = BCrypt.Net.BCrypt.HashPassword("Raiz#2026", 4);

        Assert.False((bool)(await _api.LoginAsync("raiz", "Maestra#2026"))["success"]!);
        Assert.True((bool)(await _api.LoginAsync("raiz", "Raiz#2026"))["success"]!);
        Assert.True((bool)(await _api.LoginAsync("admin", "Maestra#2026"))["success"]!);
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

    private string Everything() => string.Join('|',
        _api.Users.Rows.Select(row => $"{row.Id}:{row.RolId}:{row.Status}")
            .Concat(_api.Roles.Rows.Select(row => $"{row.Id}:{row.Name}"))
            .Concat(_api.Privileges.Select(row => $"{row.Id}:{row.RolId}:{row.CanCreate}")));

    private void AddUser(int id, string userName, int roleId, string? role, bool active = true) => _api.Users.Rows.Add(new User
    {
        Id = id, Username = userName, Email = $"{userName}@example.com", BrandId = AccountApi.BrandId, Status = active,
        RolId = roleId, Rol = role is null ? null! : new Role { Id = roleId, Name = role },
    });

    private Task<JObject> UpdateAsync(int user, int askedBy, object changes)
        => _api.SendAsync("PUT", $"user/{user}", changes, panelUser: askedBy);
}
