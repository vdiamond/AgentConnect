extern alias ApiHost;

using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentConnect.Tests.Support;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AgentConnect.Tests.Integration;

/// <summary>Acceptance cases added by specification v11, plus the ingress dot-segment regression.</summary>
[Collection("platform")]
public sealed class V11SpecTests
{
    private const string SchemaTitle = """{"properties":[{"name":"title","type":"String","required":true}]}""";

    private const string SchemaNote = """{"properties":[{"name":"note","type":"String","required":true}]}""";

    private const string SchemaBody = """{"properties":[{"name":"body","type":"String","required":true}]}""";

    private const string SchemaLabel = """{"properties":[{"name":"label","type":"String","required":true}]}""";

    private const string SchemaSummary = """{"properties":[{"name":"summary","type":"String","required":true}]}""";

    private const string SchemaUpdated = """{"properties":[{"name":"title","type":"String","required":true},{"name":"done","type":"Boolean","required":true}]}""";

    private static readonly string[] DotSegments = [".", "..", "%2e", "%2E", "%2e%2e", "%2E%2E", "%2e%2E", "%2E%2e", ".%2e", "%2e.", ".%2E", "%2E."];

    private static readonly HttpMethod[] Methods = [HttpMethod.Get, HttpMethod.Post, HttpMethod.Put, HttpMethod.Patch, HttpMethod.Delete];

    private readonly Session _session;

    public V11SpecTests(PlatformFixture platform)
    {
        _session = new Session(platform);
    }

    [Fact]
    [Trait("T", "T-106")]
    public async Task ListLists_ReturnsEachCurrentSchema()
    {
        var owner = await _session.CreateTenantAsync("Lists");
        var pair = await WorkspaceAsync(owner.Token, owner.Email, "Pair");
        var tasks = await _session.SendAsync(HttpMethod.Post, "/workspaces/" + pair + "/lists", new { name = "Tasks", description = "Work", schema = JsonDocument.Parse(SchemaTitle).RootElement }, owner.Token);
        Assert.Equal(200, tasks.Status);
        AssertListView(Json(tasks.Body), true);
        var notes = await _session.ToolAsync(owner.Token, "create_list", new Dictionary<string, object?>
        {
            ["workspaceId"] = pair,
            ["name"] = "Notes",
            ["schema"] = Session.Node(SchemaNote),
        });
        Assert.False(notes.IsError);
        AssertListView(Json(notes.Text), false);
        var tasksId = Json(tasks.Body).GetProperty("id").GetString()!;
        var notesId = Json(notes.Text).GetProperty("id").GetString()!;

        var updated = await _session.SendAsync(HttpMethod.Put, "/workspaces/" + pair + "/lists/" + tasksId + "/schema", JsonDocument.Parse(SchemaUpdated).RootElement, owner.Token);
        Assert.Equal(200, updated.Status);
        Assert.Equal(2, Json(updated.Body).GetProperty("schemaVersion").GetInt32());

        var rest = Json((await _session.SendAsync(HttpMethod.Get, "/workspaces/" + pair + "/lists", null, owner.Token)).Body);
        var mcp = await _session.ToolAsync(owner.Token, "list_lists", new Dictionary<string, object?> { ["workspaceId"] = pair });
        Assert.False(mcp.IsError);
        var mcpBody = Json(mcp.Text);
        await AssertEntryAsync(owner.Token, pair, Entry(rest, tasksId), "Tasks", "Work", false);
        await AssertEntryAsync(owner.Token, pair, Entry(rest, notesId), "Notes", null, false);
        await AssertEntryAsync(owner.Token, pair, Entry(mcpBody, tasksId), "Tasks", "Work", true);
        await AssertEntryAsync(owner.Token, pair, Entry(mcpBody, notesId), "Notes", null, true);
        Assert.Equal(2, Entry(rest, tasksId).GetProperty("schemaVersion").GetInt32());
        Assert.Equal(1, Entry(rest, notesId).GetProperty("schemaVersion").GetInt32());
        Assert.False(JsonElement.DeepEquals(Entry(rest, tasksId).GetProperty("schema"), Entry(rest, notesId).GetProperty("schema")));
        using (var expected = JsonDocument.Parse(SchemaUpdated))
        {
            var schema = Json((await _session.SendAsync(HttpMethod.Get, "/workspaces/" + pair + "/lists/" + tasksId + "/schema", null, owner.Token)).Body);
            Assert.True(JsonElement.DeepEquals(expected.RootElement, schema.GetProperty("schema")));
            Assert.True(JsonElement.DeepEquals(expected.RootElement, Entry(mcpBody, tasksId).GetProperty("schema")));
        }

        var renamed = await _session.ToolAsync(owner.Token, "update_list", new Dictionary<string, object?>
        {
            ["workspaceId"] = pair,
            ["listId"] = notesId,
            ["description"] = "Later",
        });
        Assert.False(renamed.IsError);
        AssertListView(Json(renamed.Text), true);
        Assert.Equal(1, Json(renamed.Text).GetProperty("schemaVersion").GetInt32());
        var patched = await _session.SendAsync(HttpMethod.Patch, "/workspaces/" + pair + "/lists/" + tasksId, new { description = "Edited" }, owner.Token);
        Assert.Equal(200, patched.Status);
        AssertListView(Json(patched.Body), true);
        Assert.Equal(2, Json(patched.Body).GetProperty("schemaVersion").GetInt32());

        var pages = await WorkspaceAsync(owner.Token, owner.Email, "Pages");
        var made = new (string Name, string? Description, string Schema)[]
        {
            ("Tasks", "alpha", SchemaTitle),
            ("Notes", null, SchemaNote),
            ("Bugs", null, SchemaBody),
            ("Data", "records", SchemaLabel),
            ("Plan", null, SchemaSummary),
        };
        foreach (var list in made)
        {
            var response = await _session.SendAsync(HttpMethod.Post, "/workspaces/" + pages + "/lists", new { name = list.Name, description = list.Description, schema = JsonDocument.Parse(list.Schema).RootElement }, owner.Token);
            Assert.Equal(200, response.Status);
        }

        var restPages = await RestPagesAsync(owner.Token, pages, null);
        var mcpPages = await McpPagesAsync(owner.Token, pages, null, null);
        Assert.Equal([2, 2, 1], restPages.Select(page => page.GetProperty("lists").GetArrayLength()).ToArray());
        Assert.Equal([2, 2, 1], mcpPages.Select(page => page.GetProperty("lists").GetArrayLength()).ToArray());
        Assert.True(restPages[0].TryGetProperty("continuation", out _));
        Assert.True(restPages[1].TryGetProperty("continuation", out _));
        Assert.False(restPages[2].TryGetProperty("continuation", out _));
        Assert.False(mcpPages[2].TryGetProperty("continuation", out _));
        var seen = new List<string>();
        var rows = new List<int>();
        foreach (var page in restPages)
        {
            foreach (var entry in page.GetProperty("lists").EnumerateArray())
            {
                var name = entry.GetProperty("name").GetString()!;
                seen.Add(name);
                await AssertEntryAsync(owner.Token, pages, entry, name, DescriptionOf(made, name), false);
            }
        }

        Assert.Equal(made.Select(list => list.Name).Order(StringComparer.Ordinal).ToArray(), seen.Order(StringComparer.Ordinal).ToArray());
        seen.Clear();
        foreach (var page in mcpPages)
        {
            foreach (var entry in page.GetProperty("lists").EnumerateArray())
            {
                var name = entry.GetProperty("name").GetString()!;
                seen.Add(name);
                rows.Add(entry.GetProperty("row").GetInt32());
                await AssertEntryAsync(owner.Token, pages, entry, name, DescriptionOf(made, name), true);
            }
        }

        Assert.Equal(made.Select(list => list.Name).Order(StringComparer.Ordinal).ToArray(), seen.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(Enumerable.Range(1, 5).ToArray(), rows);

        var where = """{"where":[{"path":"name","op":"contains","value":"a"}]}""";
        var filtered = Json((await _session.SendAsync(HttpMethod.Get, "/workspaces/" + pages + "/lists?query=" + Uri.EscapeDataString(where), null, owner.Token)).Body);
        var filteredMcp = await _session.ToolAsync(owner.Token, "list_lists", new Dictionary<string, object?>
        {
            ["workspaceId"] = pages,
            ["where"] = Session.Node("""[{"path":"name","op":"contains","value":"a"}]"""),
        });
        Assert.False(filteredMcp.IsError);
        Assert.Equal(["Data", "Plan", "Tasks"], Names(filtered).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(["Data", "Plan", "Tasks"], Names(Json(filteredMcp.Text)).Order(StringComparer.Ordinal).ToArray());
        foreach (var entry in filtered.GetProperty("lists").EnumerateArray())
        {
            await AssertEntryAsync(owner.Token, pages, entry, entry.GetProperty("name").GetString()!, DescriptionOf(made, entry.GetProperty("name").GetString()!), false);
        }

        var order = """{"orderBy":{"path":"name","desc":true}}""";
        var ordered = Json((await _session.SendAsync(HttpMethod.Get, "/workspaces/" + pages + "/lists?query=" + Uri.EscapeDataString(order), null, owner.Token)).Body);
        var orderedMcp = await _session.ToolAsync(owner.Token, "list_lists", new Dictionary<string, object?>
        {
            ["workspaceId"] = pages,
            ["orderBy"] = Session.Node("""{"path":"name","desc":true}"""),
        });
        Assert.False(orderedMcp.IsError);
        Assert.Equal(["Tasks", "Plan", "Notes", "Data", "Bugs"], Names(ordered));
        Assert.Equal(["Tasks", "Plan", "Notes", "Data", "Bugs"], Names(Json(orderedMcp.Text)));
        foreach (var entry in ordered.GetProperty("lists").EnumerateArray())
        {
            await AssertEntryAsync(owner.Token, pages, entry, entry.GetProperty("name").GetString()!, DescriptionOf(made, entry.GetProperty("name").GetString()!), false);
        }
    }

    [Fact]
    [Trait("Bug", "dot-segment-ingress")]
    [Trait("T", "T-104")]
    public async Task CollapsedDotPaths_DoNotReachAnotherResource()
    {
        var database = new MemoryDatabase();
        var api = new WebApplicationFactory<ApiHost::AgentConnect.Program>().WithWebHostBuilder(builder =>
        {
            builder.UseUrls("http://127.0.0.1:0");
            builder.UseSetting("AgentConnect:DataProvider", "Memory");
            builder.UseSetting("AgentConnect:AdminKey", PlatformFixture.AdminKey);
            builder.UseSetting("AgentConnect:TokenEncryptionKey", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
            builder.UseSetting("AgentConnect:McpServerUrl", "http://localhost/mcp");
            builder.UseSetting("AgentConnect:RestApiUrl", "http://localhost");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<MemoryDatabase>();
                services.AddSingleton(database);
                services.RemoveAll<IEmailSender>();
                services.AddSingleton<IEmailSender>(new RecordingEmail());
                services.RemoveAll<IAuditRecorder>();
                services.AddSingleton<IAuditRecorder>(new RecordingAudit());
            });
        });
        api.UseKestrel();
        try
        {
            var client = api.CreateClient();
            var ownerEmail = "ingress-" + Guid.NewGuid().ToString("N")[..8] + "@example.com";
            var created = await SendAsync(client, HttpMethod.Post, "/tenants", new { name = "Ingress", email = ownerEmail }, PlatformFixture.AdminKey);
            Assert.Equal(200, created.Status);
            var made = Json(created.Body);
            var tenantId = made.GetProperty("id").GetString()!;
            var token = made.GetProperty("token").GetString()!;
            var workspace = Json((await SendAsync(client, HttpMethod.Post, "/workspaces", new { name = "Ops", members = new[] { new { email = ownerEmail, role = "WorkspaceOwner" } } }, null, token)).Body).GetProperty("id").GetString()!;
            var list = Json((await SendAsync(client, HttpMethod.Post, "/workspaces/" + workspace + "/lists", new { name = "Tasks", schema = JsonDocument.Parse(SchemaTitle).RootElement }, null, token)).Body).GetProperty("id").GetString()!;
            var spare = Json((await SendAsync(client, HttpMethod.Post, "/workspaces/" + workspace + "/lists", new { name = "Spare", schema = JsonDocument.Parse(SchemaNote).RootElement }, null, token)).Body).GetProperty("id").GetString()!;
            Assert.Equal(200, (await SendRawAsync(client, HttpMethod.Put, "/workspaces/" + workspace + "/lists/" + list + "/items/keep", """{"title":"kept"}""", token, null)).Status);
            var before = await SnapshotAsync(database, tenantId, workspace, list);

            var reads = 0;
            database.AfterTenantRead = () => reads++;
            database.AfterMemberRead = () => reads++;
            database.AfterWorkspaceRead = () => reads++;
            database.AfterListRead = () => reads++;
            try
            {
                foreach (var method in Methods)
                {
                    await AssertRejectedAsync(client, method, "/workspaces/" + workspace + "/lists/" + list + "/", token, null, () => reads);
                    await AssertRejectedAsync(client, method, "/workspaces/" + workspace + "/lists/" + list + "/items/?shape=full", token, null, () => reads);
                    await AssertRejectedAsync(client, method, "/workspaces/" + workspace + "/", token, null, () => reads);
                    await AssertRejectedAsync(client, method, "/tenants/" + tenantId + "/", token, PlatformFixture.AdminKey, () => reads);
                }

                foreach (var segment in DotSegments)
                {
                    foreach (var (method, path) in DotRoutes(workspace, list, segment))
                    {
                        await AssertRejectedAsync(client, method, path, token, null, () => reads);
                    }
                }

                foreach (var path in new[]
                {
                    "/Workspaces/" + workspace + "/lists/" + list + "/",
                    "/workspaces/" + workspace + "/LISTS/" + list + "/",
                    "/workspaces/" + workspace + "/Lists/" + list + "/",
                    "/workspaces/" + workspace + "/%6Cists/" + list + "/",
                    "/%77orkspaces/" + workspace + "/lists/" + list + "/",
                    "/Workspaces/" + workspace + "/",
                })
                {
                    await AssertRejectedAsync(client, HttpMethod.Delete, path, token, null, () => reads);
                }

                await AssertRejectedAsync(client, HttpMethod.Delete, "/Tenants/" + tenantId + "/", token, PlatformFixture.AdminKey, () => reads);
                await AssertRejectedAsync(client, HttpMethod.Patch, "/Workspaces/" + workspace + "/lists/" + list + "/", token, null, () => reads);
                await AssertRejectedAsync(client, HttpMethod.Get, "/workspaces/" + workspace + "/lists/" + list + "/Items/", token, null, () => reads);
                await AssertRejectedAsync(client, HttpMethod.Get, "/workspaces/" + workspace + "/lists/" + list + "/Items/?shape=full", token, null, () => reads);
                await AssertRejectedAsync(client, HttpMethod.Get, "/workspaces/" + workspace + "/lists/" + list + "/%69tems/", token, null, () => reads);
                await AssertRejectedAsync(client, HttpMethod.Get, "/workspaces/" + workspace + "/lists/" + list + "/%69tems/?shape=full", token, null, () => reads);
                await AssertRejectedAsync(client, HttpMethod.Delete, "/%77orkspaces/" + workspace + "/", token, null, () => reads);
                await AssertRejectedAsync(client, HttpMethod.Delete, "/%74enants/" + tenantId + "/", token, PlatformFixture.AdminKey, () => reads);
                var absolute = await SendAbsoluteFormAsync(client.BaseAddress!, HttpMethod.Delete, "/workspaces/" + workspace + "/lists/" + list + "/", null, token, null);
                Assert.True(absolute.Status == 400 && Error(absolute.Body) == "itemId: invalid", "absolute-form list -> " + absolute.Status + " " + absolute.Body);
                var absoluteWorkspace = await SendAbsoluteFormAsync(client.BaseAddress!, HttpMethod.Delete, "/workspaces/" + workspace + "/", null, token, null);
                Assert.True(absoluteWorkspace.Status == 400 && Error(absoluteWorkspace.Body) == "itemId: invalid", "absolute-form workspace -> " + absoluteWorkspace.Status + " " + absoluteWorkspace.Body);
                var absoluteItems = await SendAbsoluteFormAsync(client.BaseAddress!, HttpMethod.Get, "/workspaces/" + workspace + "/lists/" + list + "/items/", null, token, null);
                Assert.True(absoluteItems.Status == 400 && Error(absoluteItems.Body) == "itemId: invalid", "absolute-form items -> " + absoluteItems.Status + " " + absoluteItems.Body);
                var absoluteTenant = await SendAbsoluteFormAsync(client.BaseAddress!, HttpMethod.Delete, "/tenants/" + tenantId + "/", null, token, PlatformFixture.AdminKey);
                Assert.True(absoluteTenant.Status == 400 && Error(absoluteTenant.Body) == "itemId: invalid", "absolute-form tenant -> " + absoluteTenant.Status + " " + absoluteTenant.Body);
                Assert.Equal(0, reads);
            }
            finally
            {
                database.AfterTenantRead = null;
                database.AfterMemberRead = null;
                database.AfterWorkspaceRead = null;
                database.AfterListRead = null;
            }

            await AssertSnapshotAsync(database, tenantId, workspace, list, before);

            var schema = await SendRawAsync(client, HttpMethod.Get, "/workspaces/" + workspace + "/lists/" + list + "/schema/", null, token, null);
            Assert.Equal(200, schema.Status);
            var plainSchema = await SendAsync(client, HttpMethod.Get, "/workspaces/" + workspace + "/lists/" + list + "/schema", null, null, token);
            Assert.Equal(200, plainSchema.Status);
            Assert.True(JsonElement.DeepEquals(Json(plainSchema.Body).GetProperty("schema"), Json(schema.Body).GetProperty("schema")));
            Assert.Equal(before.SchemaVersion, Json(schema.Body).GetProperty("schemaVersion").GetInt32());

            var lists = await SendRawAsync(client, HttpMethod.Get, "/workspaces/" + workspace + "/lists/", null, token, null);
            Assert.Equal(200, lists.Status);
            Assert.Contains("Tasks", lists.Body, StringComparison.Ordinal);
            var members = await SendRawAsync(client, HttpMethod.Get, "/workspaces/" + workspace + "/members/", null, token, null);
            Assert.Equal(200, members.Status);
            Assert.Contains(ownerEmail, members.Body, StringComparison.Ordinal);
            var workspaces = await SendRawAsync(client, HttpMethod.Get, "/workspaces/", null, token, null);
            Assert.Equal(200, workspaces.Status);
            Assert.Contains("Ops", workspaces.Body, StringComparison.Ordinal);
            var tenantMembers = await SendRawAsync(client, HttpMethod.Get, "/members/", null, token, null);
            Assert.Equal(200, tenantMembers.Status);
            Assert.Contains(ownerEmail, tenantMembers.Body, StringComparison.Ordinal);

            var doubled = await SendRawAsync(client, HttpMethod.Delete, "/workspaces/" + workspace + "//lists/" + list, null, token, null);
            Assert.Equal(404, doubled.Status);
            var encoded = await SendRawAsync(client, HttpMethod.Get, "/workspaces/" + workspace + "/lists/" + list + "/items/keep%2F", null, token, null);
            Assert.Equal(400, encoded.Status);
            Assert.Equal("itemId: invalid", Error(encoded.Body));
            await AssertSnapshotAsync(database, tenantId, workspace, list, before);

            foreach (var itemId in new[] { "a.b", "...", ".x", "a..b" })
            {
                var path = "/workspaces/" + workspace + "/lists/" + list + "/items/" + itemId;
                var put = await SendRawAsync(client, HttpMethod.Put, path, """{"title":"ok"}""", token, null);
                Assert.Equal(200, put.Status);
                Assert.Equal(itemId, Json(put.Body).GetProperty("id").GetString());
                var got = await SendRawAsync(client, HttpMethod.Get, path, null, token, null);
                Assert.Equal(200, got.Status);
                Assert.Equal(200, (await SendRawAsync(client, HttpMethod.Delete, path, null, token, null)).Status);
            }

            var listed = await SendAsync(client, HttpMethod.Get, "/workspaces", null, null, token);
            Assert.Equal(200, listed.Status);
            Assert.Contains("Ops", listed.Body, StringComparison.Ordinal);
            var item = await SendAsync(client, HttpMethod.Get, "/workspaces/" + workspace + "/lists/" + list + "/items/keep", null, null, token);
            Assert.Equal(200, item.Status);
            Assert.Equal("kept", Json(item.Body).GetProperty("data").GetProperty("title").GetString());

            var patched = await SendAsync(client, HttpMethod.Patch, "/workspaces/" + workspace + "/lists/" + list, new { description = "Kept" }, null, token);
            Assert.Equal(200, patched.Status);
            Assert.False(Json(patched.Body).TryGetProperty("schema", out _));
            Assert.Equal("Tasks", Json(patched.Body).GetProperty("name").GetString());
            var replaced = await SendRawAsync(client, HttpMethod.Put, "/workspaces/" + workspace + "/lists/" + list + "/schema", SchemaUpdated, token, null);
            Assert.Equal(200, replaced.Status);
            Assert.Equal(before.SchemaVersion + 1, Json(replaced.Body).GetProperty("schemaVersion").GetInt32());

            var deletedItem = await SendRawAsync(client, HttpMethod.Delete, "/workspaces/" + workspace + "/lists/" + list + "/items/keep/", null, token, null);
            Assert.Equal(200, deletedItem.Status);
            Assert.True(Json(deletedItem.Body).GetProperty("deleted").GetBoolean());
            Assert.Null(await database.GetAsync(tenantId, workspace, list, "keep", CancellationToken.None));
            var still = await database.GetAsync(tenantId, workspace, list, CancellationToken.None);
            Assert.Equal("Tasks", still!.Name);
            Assert.Null(still.DeletedAt);

            var deletedList = await SendAsync(client, HttpMethod.Delete, "/workspaces/" + workspace + "/lists/" + spare, null, null, token);
            Assert.Equal(200, deletedList.Status);
            Assert.NotNull((await database.GetAsync(tenantId, workspace, spare, CancellationToken.None))!.DeletedAt);
            var deletedTenant = await SendAsync(client, HttpMethod.Delete, "/tenants/" + tenantId, null, PlatformFixture.AdminKey);
            Assert.Equal(200, deletedTenant.Status);
            Assert.NotNull((await database.GetAsync(tenantId, CancellationToken.None))!.DeletedAt);
        }
        finally
        {
            await api.DisposeAsync();
        }
    }

    #region private

    private async Task<string> WorkspaceAsync(string token, string email, string name)
    {
        var response = await _session.SendAsync(HttpMethod.Post, "/workspaces", new { name, members = new[] { new { email, role = "WorkspaceOwner" } } }, token);
        Assert.Equal(200, response.Status);
        return Json(response.Body).GetProperty("id").GetString()!;
    }

    private async Task AssertEntryAsync(string token, string workspace, JsonElement entry, string name, string? description, bool row)
    {
        Assert.Equal(name, entry.GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Object, entry.GetProperty("schema").ValueKind);
        if (description is null)
        {
            Assert.False(entry.TryGetProperty("description", out _));
        }
        else
        {
            Assert.Equal(description, entry.GetProperty("description").GetString());
        }

        var id = entry.GetProperty("id").GetString()!;
        var schemaResponse = await _session.SendAsync(HttpMethod.Get, "/workspaces/" + workspace + "/lists/" + id + "/schema", null, token);
        Assert.Equal(200, schemaResponse.Status);
        var schema = Json(schemaResponse.Body);
        Assert.Equal(schema.GetProperty("schemaVersion").GetInt32(), entry.GetProperty("schemaVersion").GetInt32());
        Assert.True(JsonElement.DeepEquals(schema.GetProperty("schema"), entry.GetProperty("schema")));
        var mcp = await _session.ToolAsync(token, "get_schema", new Dictionary<string, object?> { ["workspaceId"] = workspace, ["listId"] = id });
        Assert.False(mcp.IsError);
        Assert.True(JsonElement.DeepEquals(schema.GetProperty("schema"), Json(mcp.Text).GetProperty("schema")));
        var names = entry.EnumerateObject().Select(property => property.Name).ToArray();
        var expected = new List<string> { "id", "name", "schemaVersion" };
        if (description is not null)
        {
            expected.Add("description");
        }

        expected.Add("schema");
        if (row)
        {
            expected.Add("row");
        }
        else
        {
            Assert.False(entry.TryGetProperty("row", out _));
        }

        Assert.Equal(expected, names);
    }

    private async Task<List<JsonElement>> RestPagesAsync(string token, string workspace, string? query)
    {
        var pages = new List<JsonElement>();
        string? continuation = null;
        for (var index = 0; index < 4; index++)
        {
            var url = "/workspaces/" + workspace + "/lists?pageSize=2";
            if (query is not null)
            {
                url += "&query=" + Uri.EscapeDataString(query);
            }

            if (continuation is not null)
            {
                url += "&continuation=" + Uri.EscapeDataString(continuation);
            }

            var response = await _session.SendAsync(HttpMethod.Get, url, null, token);
            Assert.Equal(200, response.Status);
            var body = Json(response.Body);
            pages.Add(body);
            if (!body.TryGetProperty("continuation", out var tokenElement))
            {
                return pages;
            }

            continuation = tokenElement.GetString();
        }

        throw new InvalidOperationException("The list did not end.");
    }

    private async Task<List<JsonElement>> McpPagesAsync(string token, string workspace, string? where, string? orderBy)
    {
        var pages = new List<JsonElement>();
        string? continuation = null;
        for (var index = 0; index < 4; index++)
        {
            var arguments = new Dictionary<string, object?>
            {
                ["workspaceId"] = workspace,
                ["pageSize"] = 2,
            };
            if (where is not null)
            {
                arguments["where"] = Session.Node(where);
            }

            if (orderBy is not null)
            {
                arguments["orderBy"] = Session.Node(orderBy);
            }

            if (continuation is not null)
            {
                arguments["continuation"] = continuation;
            }

            var result = await _session.ToolAsync(token, "list_lists", arguments);
            Assert.False(result.IsError);
            var body = Json(result.Text);
            pages.Add(body);
            if (!body.TryGetProperty("continuation", out var tokenElement))
            {
                return pages;
            }

            continuation = tokenElement.GetString();
        }

        throw new InvalidOperationException("The list did not end.");
    }

    private static async Task AssertRejectedAsync(HttpClient client, HttpMethod method, string path, string token, string? admin, Func<int> reads)
    {
        var json = method == HttpMethod.Get || method == HttpMethod.Delete ? null : """{"name":"Hacked","title":"nope"}""";
        var response = await SendRawAsync(client, method, path, json, token, admin);
        Assert.True(response.Status == 400 && Error(response.Body) == "itemId: invalid", method.Method + " " + path + " -> " + response.Status + " " + response.Body);
        Assert.True(reads() == 0, method.Method + " " + path + " read stored data");
    }

    private static async Task<Snapshot> SnapshotAsync(MemoryDatabase database, string tenantId, string workspaceId, string listId)
    {
        var list = await database.GetAsync(tenantId, workspaceId, listId, CancellationToken.None);
        var item = await database.GetAsync(tenantId, workspaceId, listId, "keep", CancellationToken.None);
        return new Snapshot(list!.Name, list.Schema, list.SchemaVersion, item!.Data.GetProperty("title").GetString()!);
    }

    private static async Task AssertSnapshotAsync(MemoryDatabase database, string tenantId, string workspaceId, string listId, Snapshot before)
    {
        var tenant = await database.GetAsync(tenantId, CancellationToken.None);
        Assert.Equal(TenantStatuses.Active, tenant!.Status);
        Assert.Null(tenant.DeletedAt);
        var workspace = await ((IWorkspaceRepository)database).GetAsync(tenantId, workspaceId, CancellationToken.None);
        Assert.Equal("Ops", workspace!.Name);
        Assert.Null(workspace.DeletedAt);
        var list = await database.GetAsync(tenantId, workspaceId, listId, CancellationToken.None);
        Assert.Equal(before.ListName, list!.Name);
        Assert.Equal(before.Schema, list.Schema);
        Assert.Equal(before.SchemaVersion, list.SchemaVersion);
        Assert.Null(list.DeletedAt);
        var item = await database.GetAsync(tenantId, workspaceId, listId, "keep", CancellationToken.None);
        Assert.Equal(before.ItemTitle, item!.Data.GetProperty("title").GetString());
    }

    private static IEnumerable<(HttpMethod Method, string Path)> DotRoutes(string workspace, string list, string segment)
    {
        string[] paths =
        [
            "/workspaces/" + segment,
            "/workspaces/" + workspace + "/lists/" + segment,
            "/workspaces/" + workspace + "/lists/" + list + "/items/" + segment,
        ];
        HttpMethod[] methods = [HttpMethod.Get, HttpMethod.Patch, HttpMethod.Put, HttpMethod.Delete];
        foreach (var path in paths)
        {
            foreach (var method in methods)
            {
                yield return (method, path);
            }
        }
    }

    private static async Task<(int Status, string Body)> SendAsync(HttpClient client, HttpMethod method, string url, object? body, string? admin, string? token = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (admin is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Admin-Key", admin);
        }

        using var response = await client.SendAsync(request);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<(int Status, string Body)> SendRawAsync(HttpClient client, HttpMethod method, string path, string? json, string? token, string? admin)
    {
        var authority = client.BaseAddress!.GetLeftPart(UriPartial.Authority);
        if (!Uri.TryCreate(authority + path, new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true }, out var uri))
        {
            throw new InvalidOperationException("The raw target could not be built.");
        }

        using var request = new HttpRequestMessage(method, uri);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (admin is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Admin-Key", admin);
        }

        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        using var response = await client.SendAsync(request);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<(int Status, string Body)> SendAbsoluteFormAsync(Uri baseUri, HttpMethod method, string path, string? json, string? token, string? admin)
    {
        var host = baseUri.Authority;
        var target = baseUri.GetLeftPart(UriPartial.Authority) + path;
        var builder = new StringBuilder();
        builder.Append(method.Method).Append(' ').Append(target).Append(" HTTP/1.1\r\n");
        builder.Append("Host: ").Append(host).Append("\r\n");
        if (token is not null)
        {
            builder.Append("Authorization: Bearer ").Append(token).Append("\r\n");
        }

        if (admin is not null)
        {
            builder.Append("X-Admin-Key: ").Append(admin).Append("\r\n");
        }

        if (json is not null)
        {
            builder.Append("Content-Type: application/json\r\n");
            builder.Append("Content-Length: ").Append(Encoding.UTF8.GetByteCount(json).ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        }

        builder.Append("Connection: close\r\n\r\n");
        if (json is not null)
        {
            builder.Append(json);
        }

        using var tcp = new TcpClient();
        await tcp.ConnectAsync(baseUri.Host, baseUri.Port);
        await using var stream = tcp.GetStream();
        var payload = Encoding.UTF8.GetBytes(builder.ToString());
        await stream.WriteAsync(payload);
        using var memory = new MemoryStream();
        var buffer = new byte[1024];
        while (true)
        {
            var read = await stream.ReadAsync(buffer);
            if (read == 0)
            {
                break;
            }

            memory.Write(buffer, 0, read);
        }

        var response = Encoding.UTF8.GetString(memory.ToArray());
        var headerEnd = response.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        if (headerEnd < 0)
        {
            throw new InvalidOperationException("The response has no header end.");
        }

        var header = response[..headerEnd];
        var body = response[(headerEnd + 4)..];
        var status = int.Parse(header.Split("\r\n", 2)[0].Split(' ')[1], CultureInfo.InvariantCulture);
        if (header.Contains("Transfer-Encoding: chunked", StringComparison.OrdinalIgnoreCase))
        {
            body = ReadChunks(body);
        }

        return (status, body);
    }

    private static string ReadChunks(string body)
    {
        var result = new StringBuilder();
        var rest = body;
        while (rest.Length > 0)
        {
            var lineEnd = rest.IndexOf("\r\n", StringComparison.Ordinal);
            if (lineEnd < 0)
            {
                break;
            }

            var sizeText = rest[..lineEnd];
            var semi = sizeText.IndexOf(';');
            if (semi >= 0)
            {
                sizeText = sizeText[..semi];
            }

            var size = int.Parse(sizeText, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (size == 0)
            {
                break;
            }

            var dataStart = lineEnd + 2;
            result.Append(rest.AsSpan(dataStart, size));
            rest = rest[(dataStart + size + 2)..];
        }

        return result.ToString();
    }

    private static void AssertListView(JsonElement body, bool description)
    {
        Assert.False(body.TryGetProperty("schema", out _));
        var expected = description
            ? new[] { "id", "name", "schemaVersion", "description" }
            : new[] { "id", "name", "schemaVersion" };
        Assert.Equal(expected, body.EnumerateObject().Select(property => property.Name).ToArray());
    }

    private static JsonElement Entry(JsonElement page, string id)
    {
        return page.GetProperty("lists").EnumerateArray().Single(item => item.GetProperty("id").GetString() == id);
    }

    private static string? DescriptionOf((string Name, string? Description, string Schema)[] lists, string name)
    {
        return lists.Single(list => list.Name == name).Description;
    }

    private static string[] Names(JsonElement page)
    {
        return page.GetProperty("lists").EnumerateArray().Select(item => item.GetProperty("name").GetString()!).ToArray();
    }

    private static JsonElement Json(string body)
    {
        using var document = JsonDocument.Parse(body);
        return document.RootElement.Clone();
    }

    private static string Error(string body)
    {
        return Json(body).GetProperty("error").GetString() ?? "";
    }

    private sealed record Snapshot(string ListName, string Schema, int SchemaVersion, string ItemTitle);

    #endregion
}
