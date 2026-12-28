using System.Text.Json;
using AgentConnect.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace AgentConnect.Tests.Integration;

/// <summary>Acceptance cases added by specification v13.</summary>
[Collection("platform")]
public sealed class V13SpecTests
{
    private const string Schema = """{"properties":[{"name":"title","type":"String","required":true}]}""";

    private readonly Session _session;

    /// <summary>Initializes a new instance of the <see cref="V13SpecTests"/> class.</summary>
    /// <param name="platform">The shared platform.</param>
    public V13SpecTests(PlatformFixture platform)
    {
        _session = new Session(platform);
    }

    /// <summary>T-109. Caller-supplied ids are stored as given; omitted or null ids are GUIDs; Tips and tips differ.</summary>
    [Fact]
    [Trait("T", "T-109")]
    public async Task CallerSuppliedIds_AreStoredAsGiven()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var created = await AdminPost("/tenants", new { id = "acme-" + suffix, name = "Acme", email = "owner-" + suffix + "@example.com" });
        Assert.Equal(200, created.Status);
        Assert.Equal("acme-" + suffix, Json(created.Body).GetProperty("id").GetString());
        var token = Json(created.Body).GetProperty("token").GetString()!;

        var omitted = await AdminPost("/tenants", new { name = "Guid", email = "guid-" + suffix + "@example.com" });
        Assert.Equal(200, omitted.Status);
        Assert.True(Guid.TryParse(Json(omitted.Body).GetProperty("id").GetString(), out _));
        var nulled = await AdminPost("/tenants", """{"id":null,"name":"Null","email":"null-""" + suffix + """@example.com"}""");
        Assert.Equal(200, nulled.Status);
        Assert.True(Guid.TryParse(Json(nulled.Body).GetProperty("id").GetString(), out _));

        var tips = await _session.SendAsync(HttpMethod.Post, "/workspaces", new { id = "tips", name = "Tips" }, token);
        Assert.Equal(200, tips.Status);
        Assert.Equal("tips", Json(tips.Body).GetProperty("id").GetString());
        var omittedWorkspace = await _session.SendAsync(HttpMethod.Post, "/workspaces", new { name = "GuidW" }, token);
        Assert.True(Guid.TryParse(Json(omittedWorkspace.Body).GetProperty("id").GetString(), out _));
        var nullWorkspace = await Raw(HttpMethod.Post, "/workspaces", """{"id":null,"name":"NullW"}""", token);
        Assert.Equal(200, nullWorkspace.Status);
        Assert.True(Guid.TryParse(Json(nullWorkspace.Body).GetProperty("id").GetString(), out _));

        await _session.SendAsync(HttpMethod.Post, "/workspaces/tips/members", new { email = "owner-" + suffix + "@example.com", role = "WorkspaceOwner" }, token);
        var list = await _session.SendAsync(HttpMethod.Post, "/workspaces/tips/lists", new { id = "grok-tips", name = "Grok", schema = JsonDocument.Parse(Schema).RootElement }, token);
        Assert.Equal(200, list.Status);
        Assert.Equal("grok-tips", Json(list.Body).GetProperty("id").GetString());
        var omittedList = await _session.SendAsync(HttpMethod.Post, "/workspaces/tips/lists", new { name = "GuidL", schema = JsonDocument.Parse(Schema).RootElement }, token);
        Assert.True(Guid.TryParse(Json(omittedList.Body).GetProperty("id").GetString(), out _));
        var nullList = await Raw(HttpMethod.Post, "/workspaces/tips/lists", """{"id":null,"name":"NullL","schema":{"properties":[{"name":"title","type":"String","required":true}]}}""", token);
        Assert.Equal(200, nullList.Status);
        Assert.True(Guid.TryParse(Json(nullList.Body).GetProperty("id").GetString(), out _));
        var mcp = await _session.ToolAsync(token, "create_list", new Dictionary<string, object?>
        {
            ["workspaceId"] = "tips",
            ["id"] = "mcp-tips",
            ["name"] = "Mcp",
            ["schema"] = Session.Node(Schema),
        });
        Assert.False(mcp.IsError);
        Assert.Equal("mcp-tips", Json(mcp.Text).GetProperty("id").GetString());
        var mcpOmitted = await _session.ToolAsync(token, "create_list", new Dictionary<string, object?>
        {
            ["workspaceId"] = "tips",
            ["name"] = "McpGuid",
            ["schema"] = Session.Node(Schema),
        });
        Assert.True(Guid.TryParse(Json(mcpOmitted.Text).GetProperty("id").GetString(), out _));
        var mcpNull = await _session.ToolAsync(token, "create_list", new Dictionary<string, object?>
        {
            ["workspaceId"] = "tips",
            ["id"] = null,
            ["name"] = "McpNull",
            ["schema"] = Session.Node(Schema),
        });
        Assert.True(Guid.TryParse(Json(mcpNull.Text).GetProperty("id").GetString(), out _));

        var tipsUpper = await _session.SendAsync(HttpMethod.Post, "/workspaces", new { id = "Tips", name = "Tips upper" }, token);
        Assert.Equal(200, tipsUpper.Status);
        Assert.Equal("Tips", Json(tipsUpper.Body).GetProperty("id").GetString());
        Assert.Equal(200, (await _session.SendAsync(HttpMethod.Get, "/workspaces/tips/lists", null, token)).Status);
        await _session.SendAsync(HttpMethod.Post, "/workspaces/Tips/members", new { email = "owner-" + suffix + "@example.com", role = "WorkspaceOwner" }, token);
        Assert.Equal(200, (await _session.SendAsync(HttpMethod.Get, "/workspaces/Tips/lists", null, token)).Status);
    }

    /// <summary>T-110. Invalid caller-supplied ids fail with id: invalid; ..., .hidden and foo..bar are accepted.</summary>
    [Fact]
    [Trait("T", "T-110")]
    public async Task InvalidCallerIds_AreRejected()
    {
        var owner = await _session.CreateTenantAsync("Ids");
        await _session.SendAsync(HttpMethod.Post, "/workspaces", new { name = "Hold", members = new[] { new { email = owner.Email, role = "WorkspaceOwner" } } }, owner.Token);
        var workspace = Json((await _session.SendAsync(HttpMethod.Get, "/workspaces", null, owner.Token)).Body).GetProperty("workspaces")[0].GetProperty("id").GetString()!;
        var invalid = new object[] { "a/b", "a\\b", "a?b", "a#b", "a%b", " ", ".", "..", new string('a', 256), 5 };
        foreach (var id in invalid)
        {
            var tenant = await AdminPost("/tenants", new { id, name = "Bad", email = "bad-" + Guid.NewGuid().ToString("N")[..8] + "@example.com" });
            Assert.Equal(400, tenant.Status);
            Assert.Equal("id: invalid", Error(tenant.Body));
            var createdWorkspace = await _session.SendAsync(HttpMethod.Post, "/workspaces", new { id, name = "Bad" }, owner.Token);
            Assert.Equal(400, createdWorkspace.Status);
            Assert.Equal("id: invalid", Error(createdWorkspace.Body));
            var createdList = await _session.SendAsync(HttpMethod.Post, "/workspaces/" + workspace + "/lists", new { id, name = "Bad", schema = JsonDocument.Parse(Schema).RootElement }, owner.Token);
            Assert.Equal(400, createdList.Status);
            Assert.Equal("id: invalid", Error(createdList.Body));
            var mcp = await _session.ToolAsync(owner.Token, "create_list", new Dictionary<string, object?>
            {
                ["workspaceId"] = workspace,
                ["id"] = id,
                ["name"] = "Bad",
                ["schema"] = Session.Node(Schema),
            });
            Assert.True(mcp.IsError);
            Assert.Equal("id: invalid", mcp.Text);
        }

        foreach (var id in new[] { "...", ".hidden", "foo..bar" })
        {
            var tenant = await AdminPost("/tenants", new { id = id + Guid.NewGuid().ToString("N")[..4], name = "Ok", email = "ok-" + Guid.NewGuid().ToString("N")[..8] + "@example.com" });
            Assert.Equal(200, tenant.Status);
            var createdWorkspace = await _session.SendAsync(HttpMethod.Post, "/workspaces", new { id, name = "Ok " + id }, owner.Token);
            Assert.Equal(200, createdWorkspace.Status);
            Assert.Equal(id, Json(createdWorkspace.Body).GetProperty("id").GetString());
        }
    }

    /// <summary>T-111. An id collision with a live or deleted-but-stored record is 409; after the deletion job the id can be reused.</summary>
    [Fact]
    [Trait("T", "T-111")]
    public async Task IdCollision_IncludesDeletedRecordsUntilTheJobRemovesThem()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var tenantId = "live-" + suffix;
        var first = await AdminPost("/tenants", new { id = tenantId, name = "Live", email = "live-" + suffix + "@example.com" });
        Assert.Equal(200, first.Status);
        var again = await AdminPost("/tenants", new { id = tenantId, name = "Live2", email = "live2-" + suffix + "@example.com" });
        Assert.Equal(409, again.Status);
        Assert.Equal("id: already exists", Error(again.Body));

        var token = Json(first.Body).GetProperty("token").GetString()!;
        Assert.Equal(200, (await _session.SendAsync(HttpMethod.Post, "/workspaces", new { id = "held", name = "Held" }, token)).Status);
        var workspaceAgain = await _session.SendAsync(HttpMethod.Post, "/workspaces", new { id = "held", name = "Held2" }, token);
        Assert.Equal(409, workspaceAgain.Status);
        Assert.Equal("id: already exists", Error(workspaceAgain.Body));
        await _session.SendAsync(HttpMethod.Post, "/workspaces/held/members", new { email = "live-" + suffix + "@example.com", role = "WorkspaceOwner" }, token);
        Assert.Equal(200, (await _session.SendAsync(HttpMethod.Post, "/workspaces/held/lists", new { id = "held-list", name = "Held", schema = JsonDocument.Parse(Schema).RootElement }, token)).Status);
        var listAgain = await _session.SendAsync(HttpMethod.Post, "/workspaces/held/lists", new { id = "held-list", name = "Held2", schema = JsonDocument.Parse(Schema).RootElement }, token);
        Assert.Equal(409, listAgain.Status);
        Assert.Equal("id: already exists", Error(listAgain.Body));

        Assert.Equal(200, (await _session.Platform.SendAsync(HttpMethod.Delete, "/tenants/" + tenantId, null, null, admin: true)).Status);
        var deletedTenant = await AdminPost("/tenants", new { id = tenantId, name = "Again", email = "again-" + suffix + "@example.com" });
        Assert.Equal(409, deletedTenant.Status);
        Assert.Equal("id: already exists", Error(deletedTenant.Body));

        var owner = await _session.CreateTenantAsync("Gone");
        Assert.Equal(200, (await _session.SendAsync(HttpMethod.Post, "/workspaces", new { id = "gone-w", name = "Gone" }, owner.Token)).Status);
        Assert.Equal(200, (await _session.SendAsync(HttpMethod.Delete, "/workspaces/gone-w", null, owner.Token)).Status);
        var deletedWorkspace = await _session.SendAsync(HttpMethod.Post, "/workspaces", new { id = "gone-w", name = "Gone2" }, owner.Token);
        Assert.Equal(409, deletedWorkspace.Status);
        Assert.Equal("id: already exists", Error(deletedWorkspace.Body));

        await _session.SendAsync(HttpMethod.Post, "/workspaces", new { id = "keep", name = "Keep", members = new[] { new { email = owner.Email, role = "WorkspaceOwner" } } }, owner.Token);
        Assert.Equal(200, (await _session.SendAsync(HttpMethod.Post, "/workspaces/keep/lists", new { id = "gone-l", name = "Gone", schema = JsonDocument.Parse(Schema).RootElement }, owner.Token)).Status);
        Assert.Equal(200, (await _session.SendAsync(HttpMethod.Delete, "/workspaces/keep/lists/gone-l", null, owner.Token)).Status);
        var deletedList = await _session.SendAsync(HttpMethod.Post, "/workspaces/keep/lists", new { id = "gone-l", name = "Gone2", schema = JsonDocument.Parse(Schema).RootElement }, owner.Token);
        Assert.Equal(409, deletedList.Status);
        Assert.Equal("id: already exists", Error(deletedList.Body));

        var deletion = _session.Platform.Api.Services.GetRequiredService<DeletionService>();
        await deletion.RunUntilQuietAsync(CancellationToken.None);
        Assert.Equal(200, (await AdminPost("/tenants", new { id = tenantId, name = "Again", email = "again-" + suffix + "@example.com" })).Status);
        Assert.Equal(200, (await _session.SendAsync(HttpMethod.Post, "/workspaces", new { id = "gone-w", name = "Gone2" }, owner.Token)).Status);
        Assert.Equal(200, (await _session.SendAsync(HttpMethod.Post, "/workspaces/keep/lists", new { id = "gone-l", name = "Gone2", schema = JsonDocument.Parse(Schema).RootElement }, owner.Token)).Status);
    }

    /// <summary>T-112. Tenant description on create, list, settings and PATCH.</summary>
    [Fact]
    [Trait("T", "T-112")]
    public async Task TenantDescription_IsOptionalAndEditable()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var created = await AdminPost("/tenants", new { name = "Pilot", description = "Pilot", email = "pilot-" + suffix + "@example.com" });
        Assert.Equal(200, created.Status);
        Assert.Equal("Pilot", Json(created.Body).GetProperty("description").GetString());
        var token = Json(created.Body).GetProperty("token").GetString()!;
        var bare = await AdminPost("/tenants", new { name = "Bare", email = "bare-" + suffix + "@example.com" });
        Assert.False(Json(bare.Body).TryGetProperty("description", out _));
        var tooLong = await AdminPost("/tenants", new { name = "Long", description = new string('d', 1001), email = "long-" + suffix + "@example.com" });
        Assert.Equal(400, tooLong.Status);
        Assert.Equal("description: invalid length", Error(tooLong.Body));

        var listed = Json((await _session.Platform.SendAsync(HttpMethod.Get, "/tenants", null, null, admin: true)).Body);
        var entry = listed.GetProperty("tenants").EnumerateArray().Single(item => item.GetProperty("id").GetString() == Json(created.Body).GetProperty("id").GetString());
        Assert.Equal("Pilot", entry.GetProperty("description").GetString());
        Assert.Equal("Pilot", Json((await _session.SendAsync(HttpMethod.Get, "/tenant", null, token)).Body).GetProperty("description").GetString());

        var set = await _session.SendAsync(HttpMethod.Patch, "/tenant", new { description = "Pilot 2" }, token);
        Assert.Equal(200, set.Status);
        Assert.Equal("Pilot 2", Json(set.Body).GetProperty("description").GetString());
        var cleared = await Raw(HttpMethod.Patch, "/tenant", """{"description":null}""", token);
        Assert.Equal(200, cleared.Status);
        Assert.False(Json(cleared.Body).TryGetProperty("description", out _));
        var wrong = await Raw(HttpMethod.Patch, "/tenant", """{"description":5}""", token);
        Assert.Equal(400, wrong.Status);
        Assert.Equal("description: expected String, found Number", Error(wrong.Body));

        var readerEmail = await _session.AddMemberAsync(token, "reader");
        var reader = Json((await _session.SendAsync(HttpMethod.Post, "/members/" + Uri.EscapeDataString(readerEmail) + "/token/regenerate", new { }, token)).Body).GetProperty("token").GetString();
        _ = reader;
        var readerToken = Json((await _session.SendAsync(HttpMethod.Post, "/members", new { email = "plain-" + suffix + "@example.com" }, token)).Body).GetProperty("token").GetString()!;
        var denied = await _session.SendAsync(HttpMethod.Patch, "/tenant", new { description = "Nope" }, readerToken);
        Assert.Equal(403, denied.Status);
        Assert.Equal("$: not allowed", Error(denied.Body));
    }

    /// <summary>T-113. Member id is the lower-case email; responses have email and no id.</summary>
    [Fact]
    [Trait("T", "T-113")]
    public async Task MemberId_IsTheLowerCaseEmail()
    {
        var owner = await _session.CreateTenantAsync("Mail");
        var added = await _session.SendAsync(HttpMethod.Post, "/members", new { email = " Ann@Example.com " }, owner.Token);
        Assert.Equal(200, added.Status);
        Assert.Equal("ann@example.com", Json(added.Body).GetProperty("email").GetString());
        Assert.False(Json(added.Body).TryGetProperty("id", out _));
        var stored = await _session.Platform.Database.GetAsync(owner.TenantId, "ann@example.com", CancellationToken.None);
        Assert.NotNull(stored);
        Assert.Equal("ann@example.com", stored.Id);
        var document = JsonSerializer.Serialize(stored, CosmosJsonSerializer.Options);
        Assert.DoesNotContain("\"email\"", document, StringComparison.Ordinal);
        Assert.DoesNotContain("emailLower", document, StringComparison.Ordinal);
        var token = Json(added.Body).GetProperty("token").GetString()!;
        Assert.Equal(200, (await _session.SendAsync(HttpMethod.Get, "/workspaces", null, token)).Status);
        Assert.Equal(200, (await _session.SendAsync(HttpMethod.Post, "/members/ANN@example.com/token/send", new { }, owner.Token)).Status);

        foreach (var body in new[]
        {
            added.Body,
            (await _session.SendAsync(HttpMethod.Get, "/members", null, owner.Token)).Body,
            (await _session.SendAsync(HttpMethod.Put, "/members/ann@example.com/tenant-owner", new { isTenantOwner = false }, owner.Token)).Body,
        })
        {
            var json = Json(body);
            if (json.TryGetProperty("members", out var members))
            {
                var entry = members.EnumerateArray().Single(item => item.GetProperty("email").GetString() == "ann@example.com");
                Assert.False(entry.TryGetProperty("id", out _));
            }
            else
            {
                Assert.Equal("ann@example.com", json.GetProperty("email").GetString());
                Assert.False(json.TryGetProperty("id", out _));
            }
        }

        var queried = await _session.ToolAsync(owner.Token, "query_members", []);
        Assert.False(queried.IsError);
        var mcpMember = Json(queried.Text).GetProperty("members").EnumerateArray().Single(item => item.GetProperty("email").GetString() == "ann@example.com");
        Assert.False(mcpMember.TryGetProperty("id", out _));
        var batch = await _session.SendAsync(HttpMethod.Post, "/batch", new { operations = new[] { new { op = "get", type = "member", email = "Ann@Example.com" } } }, owner.Token);
        var batchMember = Json(batch.Body).GetProperty("results")[0].GetProperty("result");
        Assert.Equal("ann@example.com", batchMember.GetProperty("email").GetString());
        Assert.False(batchMember.TryGetProperty("id", out _));
        Assert.Equal(owner.Email, Json((await _session.SendAsync(HttpMethod.Get, "/tenant", null, owner.Token)).Body).GetProperty("firstMemberId").GetString());

        var workspace = Json((await _session.SendAsync(HttpMethod.Post, "/workspaces", new { name = "Ops", members = new[] { new { email = "Ann@Example.com", role = "WorkspaceRead" } } }, owner.Token)).Body);
        var createdMember = workspace.GetProperty("members")[0];
        Assert.Equal("ann@example.com", createdMember.GetProperty("email").GetString());
        Assert.False(createdMember.TryGetProperty("id", out _));
        var workspaceId = workspace.GetProperty("id").GetString()!;
        var assigned = Json((await _session.SendAsync(HttpMethod.Post, "/workspaces/" + workspaceId + "/members", new { email = "ANN@example.com", role = "WorkspaceWrite" }, owner.Token)).Body);
        Assert.Equal("ann@example.com", assigned.GetProperty("email").GetString());
        Assert.False(assigned.TryGetProperty("id", out _));
        var changed = Json((await _session.SendAsync(HttpMethod.Patch, "/workspaces/" + workspaceId + "/members/" + Uri.EscapeDataString("Ann@Example.com"), new { role = "WorkspaceRead" }, owner.Token)).Body);
        Assert.Equal("ann@example.com", changed.GetProperty("email").GetString());
        Assert.False(changed.TryGetProperty("id", out _));
        var listed = Json((await _session.SendAsync(HttpMethod.Get, "/workspaces/" + workspaceId + "/members", null, owner.Token)).Body).GetProperty("members")[0];
        Assert.Equal("ann@example.com", listed.GetProperty("email").GetString());
        Assert.False(listed.TryGetProperty("id", out _));
        var mcpListed = await _session.ToolAsync(owner.Token, "list_workspace_members", new Dictionary<string, object?> { ["workspaceId"] = workspaceId });
        Assert.False(mcpListed.IsError);
        var mcpMemberRow = Json(mcpListed.Text).GetProperty("members")[0];
        Assert.Equal("ann@example.com", mcpMemberRow.GetProperty("email").GetString());
        Assert.False(mcpMemberRow.TryGetProperty("id", out _));
    }

    /// <summary>T-114. Emails with /, \, ? or # are invalid format.</summary>
    [Fact]
    [Trait("T", "T-114")]
    public async Task EmailsWithReservedCharacters_AreInvalid()
    {
        var owner = await _session.CreateTenantAsync("Chars");
        var workspace = Json((await _session.SendAsync(HttpMethod.Post, "/workspaces", new { name = "Ops", members = new[] { new { email = owner.Email, role = "WorkspaceOwner" } } }, owner.Token)).Body).GetProperty("id").GetString()!;
        foreach (var email in new[] { "a/b@example.com", "a\\b@example.com", "a?b@example.com", "a#b@example.com" })
        {
            var rest = await _session.SendAsync(HttpMethod.Post, "/members", new { email }, owner.Token);
            Assert.Equal(400, rest.Status);
            Assert.Equal("email: invalid format", Error(rest.Body));
            var mcp = await _session.ToolAsync(owner.Token, "invite_member", new Dictionary<string, object?> { ["workspaceId"] = workspace, ["email"] = email, ["role"] = "WorkspaceRead" });
            Assert.True(mcp.IsError);
            Assert.Equal("email: invalid format", mcp.Text);
            var batch = await _session.SendAsync(HttpMethod.Post, "/batch", new { operations = new[] { new { op = "upsert", type = "member", email } } }, owner.Token);
            Assert.Equal(200, batch.Status);
            Assert.Equal(400, Json(batch.Body).GetProperty("results")[0].GetProperty("status").GetInt32());
            Assert.Equal("email: invalid format", Json(batch.Body).GetProperty("results")[0].GetProperty("error").GetString());
        }
    }

    /// <summary>T-115. A deleted Member email can be added again at once with a new token.</summary>
    [Fact]
    [Trait("T", "T-115")]
    public async Task DeletedMember_CanBeAddedAgainAtOnce()
    {
        var owner = await _session.CreateTenantAsync("Again");
        var first = await _session.SendAsync(HttpMethod.Post, "/members", new { email = "ann@example.com" }, owner.Token);
        var firstToken = Json(first.Body).GetProperty("token").GetString()!;
        Assert.Equal(200, (await _session.SendAsync(HttpMethod.Delete, "/members/ann@example.com", null, owner.Token)).Status);
        var second = await _session.SendAsync(HttpMethod.Post, "/members", new { email = "ann@example.com" }, owner.Token);
        Assert.Equal(200, second.Status);
        var secondToken = Json(second.Body).GetProperty("token").GetString()!;
        Assert.NotEqual(firstToken, secondToken);
        Assert.Equal(401, (await _session.SendAsync(HttpMethod.Get, "/workspaces", null, firstToken)).Status);
        Assert.Equal(200, (await _session.SendAsync(HttpMethod.Get, "/workspaces", null, secondToken)).Status);
    }

    /// <summary>T-116. get_list and GET one List for each Workspace role.</summary>
    [Fact]
    [Trait("T", "T-116")]
    public async Task GetList_ReturnsTheListViewForEachRole()
    {
        var owner = await _session.CreateTenantAsync("One");
        var workspace = Json((await _session.SendAsync(HttpMethod.Post, "/workspaces", new { name = "Ops", members = new[] { new { email = owner.Email, role = "WorkspaceOwner" } } }, owner.Token)).Body).GetProperty("id").GetString()!;
        var described = Json((await _session.SendAsync(HttpMethod.Post, "/workspaces/" + workspace + "/lists", new { name = "Described", description = "Work", schema = JsonDocument.Parse(Schema).RootElement }, owner.Token)).Body).GetProperty("id").GetString()!;
        var plain = Json((await _session.SendAsync(HttpMethod.Post, "/workspaces/" + workspace + "/lists", new { name = "Plain", schema = JsonDocument.Parse(Schema).RootElement }, owner.Token)).Body).GetProperty("id").GetString()!;
        var write = await Invite(owner.Token, workspace, "WorkspaceWrite");
        var read = await Invite(owner.Token, workspace, "WorkspaceRead");
        foreach (var token in new[] { owner.Token, write, read })
        {
            await AssertListAsync(token, workspace, described, true);
            await AssertListAsync(token, workspace, plain, false);
        }

        Assert.Equal(200, (await _session.SendAsync(HttpMethod.Delete, "/workspaces/" + workspace + "/lists/" + plain, null, owner.Token)).Status);
        Assert.Equal(404, (await _session.SendAsync(HttpMethod.Get, "/workspaces/" + workspace + "/lists/" + plain, null, owner.Token)).Status);
        Assert.Equal("$: not found", Error((await _session.SendAsync(HttpMethod.Get, "/workspaces/" + workspace + "/lists/" + plain, null, owner.Token)).Body));
        var deletedMcp = await _session.ToolAsync(owner.Token, "get_list", new Dictionary<string, object?> { ["workspaceId"] = workspace, ["listId"] = plain });
        Assert.Equal("$: not found", deletedMcp.Text);
        Assert.Equal(404, (await _session.SendAsync(HttpMethod.Get, "/workspaces/" + workspace + "/lists/missing", null, owner.Token)).Status);
        Assert.Equal("$: not found", Error((await _session.SendAsync(HttpMethod.Get, "/workspaces/" + workspace + "/lists/missing", null, owner.Token)).Body));
        var missingMcp = await _session.ToolAsync(owner.Token, "get_list", new Dictionary<string, object?> { ["workspaceId"] = workspace, ["listId"] = "missing" });
        Assert.Equal("$: not found", missingMcp.Text);
        var outsiderEmail = await _session.AddMemberAsync(owner.Token, "out");
        var outsider = Json((await _session.SendAsync(HttpMethod.Post, "/members", new { email = "hid-" + Guid.NewGuid().ToString("N")[..8] + "@example.com" }, owner.Token)).Body).GetProperty("token").GetString()!;
        _ = outsiderEmail;
        Assert.Equal(404, (await _session.SendAsync(HttpMethod.Get, "/workspaces/" + workspace + "/lists/" + described, null, outsider)).Status);
        var hidden = await _session.ToolAsync(outsider, "get_list", new Dictionary<string, object?> { ["workspaceId"] = workspace, ["listId"] = described });
        Assert.Equal("$: not found", hidden.Text);
    }

    /// <summary>T-117. Schema plus name on update; invalid schema changes nothing; same schema bumps version; PATCH id is unknown.</summary>
    [Fact]
    [Trait("T", "T-117")]
    public async Task ListUpdate_CanChangeTheSchema()
    {
        var owner = await _session.CreateTenantAsync("Schema");
        var workspace = Json((await _session.SendAsync(HttpMethod.Post, "/workspaces", new { name = "Ops", members = new[] { new { email = owner.Email, role = "WorkspaceOwner" } } }, owner.Token)).Body).GetProperty("id").GetString()!;
        var list = Json((await _session.SendAsync(HttpMethod.Post, "/workspaces/" + workspace + "/lists", new { name = "Tasks", schema = JsonDocument.Parse(Schema).RootElement }, owner.Token)).Body).GetProperty("id").GetString()!;
        var next = """{"properties":[{"name":"title","type":"String","required":true},{"name":"note","type":"String"}]}""";
        var updated = await _session.SendAsync(HttpMethod.Patch, "/workspaces/" + workspace + "/lists/" + list, new { name = "Renamed", schema = JsonDocument.Parse(next).RootElement }, owner.Token);
        Assert.Equal(200, updated.Status);
        Assert.Equal("Renamed", Json(updated.Body).GetProperty("name").GetString());
        Assert.Equal(2, Json(updated.Body).GetProperty("schemaVersion").GetInt32());
        Assert.False(Json(updated.Body).TryGetProperty("schema", out _));
        Assert.Equal(["id", "name", "schemaVersion"], Json(updated.Body).EnumerateObject().Select(property => property.Name).ToArray());
        var mcp = await _session.ToolAsync(owner.Token, "update_list", new Dictionary<string, object?>
        {
            ["workspaceId"] = workspace,
            ["listId"] = list,
            ["name"] = "Again",
            ["schema"] = Session.Node(next),
        });
        Assert.False(mcp.IsError);
        Assert.Equal(3, Json(mcp.Text).GetProperty("schemaVersion").GetInt32());
        Assert.False(Json(mcp.Text).TryGetProperty("schema", out _));

        var invalid = await _session.SendAsync(HttpMethod.Patch, "/workspaces/" + workspace + "/lists/" + list, new { name = "Nope", schema = JsonDocument.Parse("""{"properties":[{"name":"n","type":"Nope"}]}""").RootElement }, owner.Token);
        Assert.Equal(400, invalid.Status);
        var stored = Json((await _session.SendAsync(HttpMethod.Get, "/workspaces/" + workspace + "/lists/" + list, null, owner.Token)).Body);
        Assert.Equal("Again", stored.GetProperty("name").GetString());
        Assert.Equal(3, stored.GetProperty("schemaVersion").GetInt32());

        var same = await _session.SendAsync(HttpMethod.Patch, "/workspaces/" + workspace + "/lists/" + list, new { schema = JsonDocument.Parse(next).RootElement }, owner.Token);
        Assert.Equal(200, same.Status);
        Assert.Equal(4, Json(same.Body).GetProperty("schemaVersion").GetInt32());
        var withId = await Raw(HttpMethod.Patch, "/workspaces/" + workspace + "/lists/" + list, """{"id":"other"}""", owner.Token);
        Assert.Equal(400, withId.Status);
        Assert.Equal("id: unknown field", Error(withId.Body));
    }

    /// <summary>T-118. Batch workspace and list upsert is a true upsert.</summary>
    [Fact]
    [Trait("T", "T-118")]
    public async Task BatchUpsert_CreatesOrUpdatesById()
    {
        var owner = await _session.CreateTenantAsync("Batch");
        var created = await Batch(owner.Token, new { op = "upsert", type = "workspace", workspaceId = "tips", name = "Tips" });
        Assert.Equal(200, Status(created, 0));
        Assert.Equal("tips", Result(created, 0).GetProperty("id").GetString());
        await _session.SendAsync(HttpMethod.Post, "/workspaces/tips/members", new { email = owner.Email, role = "WorkspaceOwner" }, owner.Token);
        var updated = await Batch(owner.Token, new { op = "upsert", type = "workspace", workspaceId = "tips", description = "Desk" });
        Assert.Equal(200, Status(updated, 0));
        Assert.Equal("Desk", Result(updated, 0).GetProperty("description").GetString());

        var writerEmail = await _session.AddMemberAsync(owner.Token, "writer");
        var writer = Json((await _session.SendAsync(HttpMethod.Post, "/members", new { email = "wo-" + Guid.NewGuid().ToString("N")[..8] + "@example.com" }, owner.Token)).Body).GetProperty("token").GetString()!;
        _ = writerEmail;
        var denied = await Batch(writer, new { op = "upsert", type = "workspace", workspaceId = "fresh", name = "Fresh" });
        Assert.Equal(403, Status(denied, 0));
        Assert.Equal("$: not allowed", ErrorOf(denied, 0));
        Assert.DoesNotContain("fresh", (await _session.SendAsync(HttpMethod.Get, "/workspaces", null, owner.Token)).Body, StringComparison.Ordinal);

        var missingName = await Batch(owner.Token, new { op = "upsert", type = "workspace", workspaceId = "named" });
        Assert.Equal(400, Status(missingName, 0));
        Assert.Equal("operations[0].name: required", ErrorOf(missingName, 0));

        await _session.SendAsync(HttpMethod.Post, "/workspaces/tips/members", new { email = owner.Email, role = "WorkspaceOwner" }, owner.Token);
        var listCreated = await Batch(owner.Token, new { op = "upsert", type = "list", workspaceId = "tips", listId = "grok", name = "Grok", schema = JsonDocument.Parse(Schema).RootElement });
        Assert.Equal(200, Status(listCreated, 0));
        Assert.Equal("grok", Result(listCreated, 0).GetProperty("id").GetString());
        Assert.Equal(1, Result(listCreated, 0).GetProperty("schemaVersion").GetInt32());
        var missingSchema = await Batch(owner.Token, new { op = "upsert", type = "list", workspaceId = "tips", listId = "other", name = "Other" });
        Assert.Equal(400, Status(missingSchema, 0));
        Assert.Equal("operations[0].schema: required", ErrorOf(missingSchema, 0));

        Assert.Equal(200, (await _session.SendAsync(HttpMethod.Delete, "/workspaces/tips/lists/grok", null, owner.Token)).Status);
        var deletedList = await Batch(owner.Token, new { op = "upsert", type = "list", workspaceId = "tips", listId = "grok", name = "Grok", schema = JsonDocument.Parse(Schema).RootElement });
        Assert.Equal(409, Status(deletedList, 0));
        Assert.Equal("id: already exists", ErrorOf(deletedList, 0));

        Assert.Equal(200, (await _session.SendAsync(HttpMethod.Post, "/workspaces", new { id = "gone", name = "Gone" }, owner.Token)).Status);
        Assert.Equal(200, (await _session.SendAsync(HttpMethod.Delete, "/workspaces/gone", null, owner.Token)).Status);
        var deletedWorkspace = await Batch(owner.Token, new { op = "upsert", type = "workspace", workspaceId = "gone", name = "Gone" });
        Assert.Equal(409, Status(deletedWorkspace, 0));
        Assert.Equal("id: already exists", ErrorOf(deletedWorkspace, 0));

        var duplicateWorkspace = await _session.SendAsync(HttpMethod.Post, "/batch", new
        {
            operations = new object[]
            {
                new { op = "upsert", type = "workspace", workspaceId = "dup", name = "One" },
                new { op = "upsert", type = "workspace", workspaceId = "dup", name = "Two" },
            },
        }, owner.Token);
        Assert.Equal(400, duplicateWorkspace.Status);
        Assert.Equal("operations[1]: duplicate target", Error(duplicateWorkspace.Body));
        var duplicateList = await _session.SendAsync(HttpMethod.Post, "/batch", new
        {
            operations = new object[]
            {
                new { op = "upsert", type = "list", workspaceId = "tips", listId = "dup", name = "One", schema = JsonDocument.Parse(Schema).RootElement },
                new { op = "upsert", type = "list", workspaceId = "tips", listId = "dup", name = "Two", schema = JsonDocument.Parse(Schema).RootElement },
            },
        }, owner.Token);
        Assert.Equal(400, duplicateList.Status);
        Assert.Equal("operations[1]: duplicate target", Error(duplicateList.Body));
    }

    #region private

    private async Task<(int Status, string Body)> AdminPost(string url, object body)
    {
        var response = await _session.Platform.SendAsync(HttpMethod.Post, url, body, null, admin: true);
        return (response.Status, response.Body);
    }

    private async Task<(int Status, string Body)> AdminPost(string url, string json)
    {
        return await Raw(HttpMethod.Post, url, json, null, admin: true);
    }

    private async Task<(int Status, string Body)> Raw(HttpMethod method, string url, string json, string? token, bool admin = false)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        if (token is not null)
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        }

        if (admin)
        {
            request.Headers.Add("X-Admin-Key", PlatformFixture.AdminKey);
        }

        using var response = await _session.Platform.ApiClient.SendAsync(request);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task AssertListAsync(string token, string workspace, string listId, bool described)
    {
        var rest = await _session.SendAsync(HttpMethod.Get, "/workspaces/" + workspace + "/lists/" + listId, null, token);
        Assert.Equal(200, rest.Status);
        var body = Json(rest.Body);
        Assert.Equal(listId, body.GetProperty("id").GetString());
        Assert.True(body.TryGetProperty("schema", out _));
        Assert.Equal(described, body.TryGetProperty("description", out _));
        var listed = Json((await _session.SendAsync(HttpMethod.Get, "/workspaces/" + workspace + "/lists", null, token)).Body)
            .GetProperty("lists").EnumerateArray().Single(item => item.GetProperty("id").GetString() == listId);
        Assert.True(JsonElement.DeepEquals(listed.GetProperty("schema"), body.GetProperty("schema")));
        var mcp = await _session.ToolAsync(token, "get_list", new Dictionary<string, object?> { ["workspaceId"] = workspace, ["listId"] = listId });
        Assert.False(mcp.IsError);
        Assert.True(JsonElement.DeepEquals(Json(mcp.Text).GetProperty("schema"), body.GetProperty("schema")));
    }

    private async Task<string> Invite(string owner, string workspace, string role)
    {
        var email = await _session.AddMemberAsync(owner, role.ToLowerInvariant());
        Assert.Equal(200, (await _session.SendAsync(HttpMethod.Post, "/workspaces/" + workspace + "/members", new { email, role }, owner)).Status);
        return Session.TokenFrom(_session.Platform.Email.For(email).Last().Body);
    }

    private async Task<(int Status, string Body)> Batch(string token, object operation)
    {
        return await _session.SendAsync(HttpMethod.Post, "/batch", new { operations = new[] { operation } }, token);
    }

    private static int Status((int Status, string Body) response, int index)
    {
        return Json(response.Body).GetProperty("results")[index].GetProperty("status").GetInt32();
    }

    private static JsonElement Result((int Status, string Body) response, int index)
    {
        return Json(response.Body).GetProperty("results")[index].GetProperty("result");
    }

    private static string ErrorOf((int Status, string Body) response, int index)
    {
        return Json(response.Body).GetProperty("results")[index].GetProperty("error").GetString()!;
    }

    private static JsonElement Json(string body)
    {
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static string Error(string body)
    {
        return Json(body).GetProperty("error").GetString()!;
    }

    #endregion
}
