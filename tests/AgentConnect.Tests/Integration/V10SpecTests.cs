extern alias ApiHost;

using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentConnect.Tests.Support;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AgentConnect.Tests.Integration;

/// <summary>Acceptance cases added by specification v10.</summary>
[Collection("platform")]
public sealed class V10SpecTests
{
    private const string Schema = """{"properties":[{"name":"title","type":"String","required":true}]}""";

    private static readonly string[] DotSegments = [".", "..", "%2e", "%2E", "%2e%2e", "%2E%2E", "%2e%2E", "%2E%2e", ".%2e", "%2e.", ".%2E", "%2E."];

    private static readonly string[] LegalItemIds = ["a.b", "...", ".x", "a..b", ".hidden", "foo..bar"];

    private readonly Session _session;

    public V10SpecTests(PlatformFixture platform)
    {
        _session = new Session(platform);
    }

    [Fact]
    [Trait("T", "T-102")]
    public async Task GetTenants_ReturnsLiveTenantsOnlyToTheOperator()
    {
        var platform = new PlatformFixture();
        try
        {
            var empty = await platform.SendAsync(HttpMethod.Get, "/tenants", null, null, admin: true);
            Assert.Equal(200, empty.Status);
            var emptyBody = Json(empty.Body);
            Assert.Equal(0, emptyBody.GetProperty("tenants").GetArrayLength());
            Assert.False(emptyBody.TryGetProperty("continuation", out _));
            Assert.Equal(["tenants"], emptyBody.EnumerateObject().Select(property => property.Name).ToArray());

            var active = await CreateAsync(platform, "North");
            var suspended = await CreateAsync(platform, "South");
            var deleted = await CreateAsync(platform, "East");
            Assert.Equal(200, (await platform.SendAsync(HttpMethod.Post, "/tenants/" + suspended.Id + "/suspend", null, null, admin: true)).Status);
            Assert.Equal(200, (await platform.SendAsync(HttpMethod.Delete, "/tenants/" + deleted.Id, null, null, admin: true)).Status);

            var listed = await platform.SendAsync(HttpMethod.Get, "/tenants", null, null, admin: true);
            Assert.Equal(200, listed.Status);
            var page = Json(listed.Body);
            var tenants = page.GetProperty("tenants").EnumerateArray().ToArray();
            Assert.Equal(2, tenants.Length);
            Assert.False(page.TryGetProperty("continuation", out _));
            AssertEntry(Tenant(tenants, active.Id), active, "Active");
            AssertEntry(Tenant(tenants, suspended.Id), suspended, "Suspended");
            Assert.DoesNotContain(deleted.Id, tenants.Select(entry => entry.GetProperty("id").GetString()));

            var north = await platform.Database.GetAsync(active.Id, CancellationToken.None);
            var south = await platform.Database.GetAsync(suspended.Id, CancellationToken.None);
            north!.Created = new DateTimeOffset(2026, 2, 2, 0, 0, 0, TimeSpan.Zero);
            south!.Created = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            await platform.Database.ReplaceAsync(north, CancellationToken.None);
            await platform.Database.ReplaceAsync(south, CancellationToken.None);
            var baseline = await platform.SendAsync(HttpMethod.Get, "/tenants", null, null, admin: true);
            Assert.Equal(200, baseline.Status);
            var baselineIds = Json(baseline.Body).GetProperty("tenants").EnumerateArray().Select(entry => entry.GetProperty("id").GetString()!).ToArray();
            Assert.Equal(new[] { suspended.Id, active.Id }, baselineIds);
            var whereUrl = "/tenants?where=" + Uri.EscapeDataString("""[{"path":"name","op":"eq","value":"no-such-tenant"}]""");
            var orderUrl = "/tenants?orderBy=" + Uri.EscapeDataString("""{"path":"name"}""");
            var filtered = await platform.SendAsync(HttpMethod.Get, whereUrl, null, null, admin: true);
            var ordered = await platform.SendAsync(HttpMethod.Get, orderUrl, null, null, admin: true);
            Assert.Equal(200, filtered.Status);
            Assert.Equal(200, ordered.Status);
            Assert.Equal(baselineIds, Json(filtered.Body).GetProperty("tenants").EnumerateArray().Select(entry => entry.GetProperty("id").GetString()!).ToArray());
            Assert.Equal(baselineIds, Json(ordered.Body).GetProperty("tenants").EnumerateArray().Select(entry => entry.GetProperty("id").GetString()!).ToArray());

            var noKey = await platform.SendAsync(HttpMethod.Get, "/tenants", null, null, admin: false);
            var wrong = await SendAsync(platform.ApiClient, HttpMethod.Get, "/tenants", null, "wrong-key");
            var member = await platform.SendAsync(HttpMethod.Get, "/tenants", null, active.Token, admin: false);
            foreach (var denied in new[] { (noKey.Status, noKey.Body), wrong, (member.Status, member.Body) })
            {
                Assert.Equal(401, denied.Status);
                Assert.Equal("""{"error":"$: invalid admin key"}""", denied.Body);
                Assert.DoesNotContain(active.Id, denied.Body, StringComparison.Ordinal);
                Assert.DoesNotContain(active.Name, denied.Body, StringComparison.Ordinal);
                Assert.DoesNotContain("token", denied.Body, StringComparison.Ordinal);
            }
        }
        finally
        {
            await platform.DisposeAsync();
        }
    }

    [Fact]
    [Trait("T", "T-103")]
    public async Task TenantSettings_ReturnTheFullTenant()
    {
        var email = "owner-" + Guid.NewGuid().ToString("N")[..8] + "@example.com";
        var created = await _session.Platform.SendAsync(HttpMethod.Post, "/tenants", new { name = "Full", email }, null, admin: true);
        Assert.Equal(200, created.Status);
        var made = Json(created.Body);
        var token = made.GetProperty("token").GetString()!;
        var read = await _session.SendAsync(HttpMethod.Get, "/tenant", null, token);
        Assert.Equal(200, read.Status);
        var owner = From(made);
        AssertEntry(Json(read.Body), owner);

        var patched = await _session.SendAsync(HttpMethod.Patch, "/tenant", new { pageSizeDefault = 20 }, token);
        Assert.Equal(200, patched.Status);
        var after = Json(patched.Body);
        AssertEntry(after, owner, "Active", 20, 1000);
        var again = await _session.SendAsync(HttpMethod.Get, "/tenant", null, token);
        AssertEntry(Json(again.Body), owner, "Active", 20, 1000);

        var readerEmail = "reader-" + Guid.NewGuid().ToString("N")[..8] + "@example.com";
        var added = await _session.SendAsync(HttpMethod.Post, "/members", new { email = readerEmail }, token);
        Assert.Equal(200, added.Status);
        var reader = Json(added.Body).GetProperty("token").GetString()!;
        var denied = await _session.SendAsync(HttpMethod.Get, "/tenant", null, reader);
        Assert.Equal(403, denied.Status);
        Assert.Equal("$: not allowed", Error(denied.Body));
    }

    [Fact]
    [Trait("T", "T-104")]
    public async Task DotItemIds_AreRejectedBeforeRoutingAndNeverStored()
    {
        var database = new MemoryDatabase();
        var email = new RecordingEmail();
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
                services.AddSingleton<IEmailSender>(email);
                services.RemoveAll<IAuditRecorder>();
                services.AddSingleton<IAuditRecorder>(new RecordingAudit());
            });
        });
        api.UseKestrel();
        try
        {
            var client = api.CreateClient();
            var ownerEmail = "dots-" + Guid.NewGuid().ToString("N")[..8] + "@example.com";
            var created = await SendAsync(client, HttpMethod.Post, "/tenants", new { name = "Dots", email = ownerEmail }, PlatformFixture.AdminKey);
            Assert.Equal(200, created.Status);
            var made = Json(created.Body);
            var token = made.GetProperty("token").GetString()!;
            var workspace = Json((await SendAsync(client, HttpMethod.Post, "/workspaces", new { name = "Ops", members = new[] { new { email = ownerEmail, role = "WorkspaceOwner" } } }, null, token)).Body).GetProperty("id").GetString()!;
            var list = Json((await SendAsync(client, HttpMethod.Post, "/workspaces/" + workspace + "/lists", new { name = "Tasks", schema = JsonDocument.Parse(Schema).RootElement }, null, token)).Body).GetProperty("id").GetString()!;
            Assert.Equal(200, (await SendRawAsync(client, HttpMethod.Put, "/workspaces/" + workspace + "/lists/" + list + "/items/keep", """{"title":"kept"}""", token)).Status);

            var reads = 0;
            database.AfterTenantRead = () => reads++;
            database.AfterMemberRead = () => reads++;
            database.AfterWorkspaceRead = () => reads++;
            database.AfterListRead = () => reads++;
            try
            {
                foreach (var segment in DotSegments)
                {
                    foreach (var (method, path) in Routes(workspace, list, segment))
                    {
                        var json = method == HttpMethod.Patch ? """{"name":"Hacked"}""" : method == HttpMethod.Put ? """{"title":"nope"}""" : null;
                        var response = await SendRawAsync(client, method, path, json, token);
                        Assert.Equal(400, response.Status);
                        Assert.Equal("itemId: invalid", Error(response.Body));
                        Assert.True(reads == 0, method + " " + path + " read stored data");
                    }
                }
            }
            finally
            {
                database.AfterTenantRead = null;
                database.AfterMemberRead = null;
                database.AfterWorkspaceRead = null;
                database.AfterListRead = null;
            }

            var workspaces = Json((await SendAsync(client, HttpMethod.Get, "/workspaces", null, null, token)).Body).GetProperty("workspaces");
            Assert.Equal("Ops", workspaces.EnumerateArray().Single(entry => entry.GetProperty("id").GetString() == workspace).GetProperty("name").GetString());
            var lists = Json((await SendAsync(client, HttpMethod.Get, "/workspaces/" + workspace + "/lists", null, null, token)).Body).GetProperty("lists");
            Assert.Equal("Tasks", lists.EnumerateArray().Single(entry => entry.GetProperty("id").GetString() == list).GetProperty("name").GetString());
            Assert.Equal(1, Json((await SendAsync(client, HttpMethod.Get, "/workspaces/" + workspace + "/lists/" + list + "/schema", null, null, token)).Body).GetProperty("schemaVersion").GetInt32());
            Assert.Equal(["keep"], await ItemIdsAsync(client, token, workspace, list));

            foreach (var itemId in LegalItemIds)
            {
                var path = "/workspaces/" + workspace + "/lists/" + list + "/items/" + itemId;
                var put = await SendRawAsync(client, HttpMethod.Put, path, """{"title":"ok"}""", token);
                Assert.Equal(200, put.Status);
                Assert.Equal(itemId, Json(put.Body).GetProperty("id").GetString());
                var got = await SendRawAsync(client, HttpMethod.Get, path, null, token);
                Assert.Equal(200, got.Status);
                Assert.Equal(itemId, Json(got.Body).GetProperty("id").GetString());
                Assert.Equal(200, (await SendRawAsync(client, HttpMethod.Delete, path, null, token)).Status);
                Assert.Equal(404, (await SendRawAsync(client, HttpMethod.Get, path, null, token)).Status);
            }

            Assert.Equal(["keep"], await ItemIdsAsync(client, token, workspace, list));
        }
        finally
        {
            await api.DisposeAsync();
        }

        await AssertMcpAndBatchRejectDotIdsAsync();
    }

    [Fact]
    [Trait("T", "T-105")]
    public async Task GetTenants_PagesByCreatedThenId()
    {
        var platform = new PlatformFixture();
        try
        {
            var session = new Session(platform);
            var live = new List<(string Id, DateTimeOffset Created)>();
            for (var index = 0; index < 250; index++)
            {
                var made = await CreateAsync(platform, "N" + index.ToString("000"));
                live.Add((made.Id, default));
            }

            var deleted = new List<string>();
            for (var index = 0; index < 4; index++)
            {
                var made = await CreateAsync(platform, "D" + index.ToString());
                Assert.Equal(200, (await platform.SendAsync(HttpMethod.Delete, "/tenants/" + made.Id, null, null, admin: true)).Status);
                deleted.Add(made.Id);
            }

            var origin = new DateTimeOffset(2024, 6, 1, 0, 0, 0, TimeSpan.Zero);
            for (var index = 0; index < live.Count; index++)
            {
                var created = origin.AddMinutes(live.Count - index);
                var document = await platform.Database.GetAsync(live[index].Id, CancellationToken.None);
                document!.Created = created;
                await platform.Database.ReplaceAsync(document, CancellationToken.None);
                live[index] = (live[index].Id, created);
            }

            for (var index = 0; index < deleted.Count; index++)
            {
                var document = await platform.Database.GetAsync(deleted[index], CancellationToken.None);
                document!.Created = origin.AddMinutes(live.Count / 2).AddSeconds(index + 1);
                await platform.Database.ReplaceAsync(document, CancellationToken.None);
            }

            var expected = live.OrderBy(tenant => tenant.Created).ThenBy(tenant => tenant.Id, StringComparer.Ordinal).Select(tenant => tenant.Id).ToArray();
            var seen = new List<string>();
            string? continuation = null;
            var lengths = new List<int>();
            for (var page = 0; page < 3; page++)
            {
                var url = continuation is null ? "/tenants" : "/tenants?continuation=" + Uri.EscapeDataString(continuation);
                var response = await platform.SendAsync(HttpMethod.Get, url, null, null, admin: true);
                Assert.Equal(200, response.Status);
                var body = Json(response.Body);
                var entries = body.GetProperty("tenants").EnumerateArray().ToArray();
                lengths.Add(entries.Length);
                foreach (var entry in entries)
                {
                    var id = entry.GetProperty("id").GetString()!;
                    seen.Add(id);
                    Assert.DoesNotContain(id, deleted);
                    Assert.Equal(["firstMemberId", "id", "name", "pageSizeDefault", "pageSizeMax", "status"], entry.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal).ToArray());
                    Assert.False(entry.TryGetProperty("token", out _));
                    Assert.False(entry.TryGetProperty("emailSent", out _));
                }

                var hasContinuation = body.TryGetProperty("continuation", out var token);
                if (page < 2)
                {
                    Assert.True(hasContinuation);
                    continuation = token.GetString();
                    Assert.False(string.IsNullOrEmpty(continuation));
                }
                else
                {
                    Assert.False(hasContinuation);
                }
            }

            Assert.Equal([100, 100, 50], lengths);
            Assert.Equal(expected, seen);

            var capped = Json((await platform.SendAsync(HttpMethod.Get, "/tenants?pageSize=5000", null, null, admin: true)).Body);
            Assert.Equal(250, capped.GetProperty("tenants").GetArrayLength());
            Assert.False(capped.TryGetProperty("continuation", out _));
            Assert.Equal(expected, capped.GetProperty("tenants").EnumerateArray().Select(entry => entry.GetProperty("id").GetString()).ToArray());

            var badSize = await platform.SendAsync(HttpMethod.Get, "/tenants?pageSize=0", null, null, admin: true);
            Assert.Equal(400, badSize.Status);
            Assert.Equal("pageSize: must be a whole number of at least 1", Error(badSize.Body));

            var owner = await CreateAsync(platform, "Pager");
            var extra = "page-" + Guid.NewGuid().ToString("N")[..8] + "@example.com";
            Assert.Equal(200, (await platform.SendAsync(HttpMethod.Post, "/members", new { email = extra }, owner.Token, admin: false)).Status);
            var members = Json((await platform.SendAsync(HttpMethod.Get, "/members?pageSize=1", null, owner.Token, admin: false)).Body);
            var foreign = members.GetProperty("continuation").GetString()!;
            var rejected = await platform.SendAsync(HttpMethod.Get, "/tenants?continuation=" + Uri.EscapeDataString(foreign), null, null, admin: true);
            Assert.Equal(400, rejected.Status);
            Assert.Equal("continuation: invalid token", Error(rejected.Body));
        }
        finally
        {
            await platform.DisposeAsync();
        }
    }

    #region private

    private async Task AssertMcpAndBatchRejectDotIdsAsync()
    {
        var owner = await _session.CreateTenantAsync("BatchDots");
        var workspace = Json((await _session.SendAsync(HttpMethod.Post, "/workspaces", new { name = "Ops", members = new[] { new { email = owner.Email, role = "WorkspaceOwner" } } }, owner.Token)).Body).GetProperty("id").GetString()!;
        var list = Json((await _session.SendAsync(HttpMethod.Post, "/workspaces/" + workspace + "/lists", new { name = "Tasks", schema = JsonDocument.Parse(Schema).RootElement }, owner.Token)).Body).GetProperty("id").GetString()!;
        Assert.Equal(200, (await _session.SendAsync(HttpMethod.Put, "/workspaces/" + workspace + "/lists/" + list + "/items/keep", new { title = "kept" }, owner.Token)).Status);

        foreach (var itemId in new[] { ".", ".." })
        {
            foreach (var tool in new[] { "upsert_item", "get_item", "delete_item" })
            {
                var arguments = new Dictionary<string, object?>
                {
                    ["workspaceId"] = workspace,
                    ["listId"] = list,
                    ["itemId"] = itemId,
                };
                if (tool == "upsert_item")
                {
                    arguments["data"] = Session.Node("""{"title":"x"}""");
                }

                var result = await _session.ToolAsync(owner.Token, tool, arguments);
                Assert.True(result.IsError);
                Assert.Equal("itemId: invalid", result.Text);
            }

            foreach (var op in new[] { "upsert", "get", "delete" })
            {
                var operation = op == "upsert"
                    ? (object)new { op, type = "item", workspaceId = workspace, listId = list, itemId, data = new { title = "x" } }
                    : new { op, type = "item", workspaceId = workspace, listId = list, itemId };
                var rest = await _session.SendAsync(HttpMethod.Post, "/batch", new { operations = new[] { operation } }, owner.Token);
                Assert.Equal(200, rest.Status);
                var first = Json(rest.Body).GetProperty("results")[0];
                Assert.Equal(400, first.GetProperty("status").GetInt32());
                Assert.Equal("itemId: invalid", first.GetProperty("error").GetString());

                var mcp = await _session.ToolAsync(owner.Token, "batch", new Dictionary<string, object?>
                {
                    ["operations"] = Session.Node(BatchJson(op, workspace, list, itemId)),
                });
                Assert.False(mcp.IsError);
                var mcpFirst = Json(mcp.Text).GetProperty("results")[0];
                Assert.Equal(400, mcpFirst.GetProperty("status").GetInt32());
                Assert.Equal("itemId: invalid", mcpFirst.GetProperty("error").GetString());
            }
        }

        var mixed = await _session.SendAsync(HttpMethod.Post, "/batch", new
        {
            operations = new object[]
            {
                new { op = "upsert", type = "item", workspaceId = workspace, listId = list, itemId = "fresh", data = new { title = "x" } },
                new { op = "upsert", type = "item", workspaceId = workspace, listId = list, itemId = ".", data = new { title = "x" } },
            },
        }, owner.Token);
        Assert.Equal(200, mixed.Status);
        var results = Json(mixed.Body).GetProperty("results");
        Assert.Equal(424, results[0].GetProperty("status").GetInt32());
        Assert.Equal("$: not applied", results[0].GetProperty("error").GetString());
        Assert.Equal(400, results[1].GetProperty("status").GetInt32());
        Assert.Equal("itemId: invalid", results[1].GetProperty("error").GetString());

        foreach (var itemId in LegalItemIds)
        {
            var upsert = await _session.ToolAsync(owner.Token, "upsert_item", new Dictionary<string, object?>
            {
                ["workspaceId"] = workspace,
                ["listId"] = list,
                ["itemId"] = itemId,
                ["data"] = Session.Node("""{"title":"ok"}"""),
            });
            Assert.False(upsert.IsError);
            Assert.Equal(itemId, Json(upsert.Text).GetProperty("id").GetString());
            var got = await _session.ToolAsync(owner.Token, "get_item", new Dictionary<string, object?>
            {
                ["workspaceId"] = workspace,
                ["listId"] = list,
                ["itemId"] = itemId,
            });
            Assert.False(got.IsError);
            var deleted = await _session.ToolAsync(owner.Token, "delete_item", new Dictionary<string, object?>
            {
                ["workspaceId"] = workspace,
                ["listId"] = list,
                ["itemId"] = itemId,
            });
            Assert.False(deleted.IsError);
        }

        var items = Json((await _session.SendAsync(HttpMethod.Get, "/workspaces/" + workspace + "/lists/" + list + "/items?shape=ids", null, owner.Token)).Body).GetProperty("items");
        Assert.Equal("keep", items.EnumerateArray().Select(entry => entry.GetProperty("id").GetString()).Single());

        var seeded = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        _session.Platform.Database.InsertRaw(new ItemDocument
        {
            Id = ".",
            TenantId = owner.TenantId,
            WorkspaceId = workspace,
            ListId = list,
            Data = ItemDocument.ParseData("""{"title":"dot"}"""),
            SchemaVersion = 1,
            Created = seeded,
            Updated = seeded,
        });
        _session.Platform.Database.InsertRaw(new ItemDocument
        {
            Id = "..",
            TenantId = owner.TenantId,
            WorkspaceId = workspace,
            ListId = list,
            Data = ItemDocument.ParseData("""{"title":"dots"}"""),
            SchemaVersion = 1,
            Created = seeded,
            Updated = seeded.AddMinutes(1),
        });
        var seededRest = Json((await _session.SendAsync(HttpMethod.Get, "/workspaces/" + workspace + "/lists/" + list + "/items?shape=full", null, owner.Token)).Body).GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(new[] { ".", "..", "keep" }, seededRest.Select(entry => entry.GetProperty("id").GetString()!).Order(StringComparer.Ordinal).ToArray());
        Assert.All(seededRest, entry => Assert.Equal(JsonValueKind.Object, entry.GetProperty("data").ValueKind));
        var seededMcp = await _session.ToolAsync(owner.Token, "query_items", new Dictionary<string, object?>
        {
            ["workspaceId"] = workspace,
            ["listId"] = list,
            ["shape"] = "full",
        });
        Assert.False(seededMcp.IsError);
        var seededMcpItems = Json(seededMcp.Text).GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(new[] { ".", "..", "keep" }, seededMcpItems.Select(entry => entry.GetProperty("id").GetString()!).Order(StringComparer.Ordinal).ToArray());
        Assert.All(seededMcpItems, entry => Assert.Equal(JsonValueKind.Object, entry.GetProperty("data").ValueKind));
    }

    private static async Task<Made> CreateAsync(PlatformFixture platform, string name)
    {
        var email = name.ToLowerInvariant() + "-" + Guid.NewGuid().ToString("N")[..8] + "@example.com";
        var created = await platform.SendAsync(HttpMethod.Post, "/tenants", new { name, email }, null, admin: true);
        Assert.Equal(200, created.Status);
        var body = Json(created.Body);
        return new Made(body.GetProperty("id").GetString()!, name, body.GetProperty("firstMemberId").GetString()!, body.GetProperty("token").GetString()!);
    }

    private static async Task<string[]> ItemIdsAsync(HttpClient client, string token, string workspace, string list)
    {
        var response = await SendAsync(client, HttpMethod.Get, "/workspaces/" + workspace + "/lists/" + list + "/items?shape=ids", null, null, token);
        Assert.Equal(200, response.Status);
        return Json(response.Body).GetProperty("items").EnumerateArray().Select(entry => entry.GetProperty("id").GetString()!).Order(StringComparer.Ordinal).ToArray();
    }

    private static IEnumerable<(HttpMethod Method, string Path)> Routes(string workspace, string list, string segment)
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

    private static async Task<(int Status, string Body)> SendRawAsync(HttpClient client, HttpMethod method, string path, string? json, string? token)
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

        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        using var response = await client.SendAsync(request);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static string BatchJson(string op, string workspace, string list, string itemId)
    {
        var id = JsonSerializer.Serialize(itemId);
        var data = op == "upsert" ? ""","data":{"title":"x"}""" : "";
        return "[" + "{\"op\":" + JsonSerializer.Serialize(op) + ",\"type\":\"item\",\"workspaceId\":" + JsonSerializer.Serialize(workspace) + ",\"listId\":" + JsonSerializer.Serialize(list) + ",\"itemId\":" + id + data + "}]";
    }

    private static void AssertEntry(JsonElement entry, Made made, string status = "Active", int pageSizeDefault = 100, int pageSizeMax = 1000)
    {
        Assert.Equal(["firstMemberId", "id", "name", "pageSizeDefault", "pageSizeMax", "status"], entry.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(made.Id, entry.GetProperty("id").GetString());
        Assert.Equal(made.Name, entry.GetProperty("name").GetString());
        Assert.Equal(status, entry.GetProperty("status").GetString());
        Assert.Equal(pageSizeDefault, entry.GetProperty("pageSizeDefault").GetInt32());
        Assert.Equal(pageSizeMax, entry.GetProperty("pageSizeMax").GetInt32());
        Assert.Equal(made.FirstMemberId, entry.GetProperty("firstMemberId").GetString());
        Assert.False(entry.TryGetProperty("token", out _));
        Assert.False(entry.TryGetProperty("emailSent", out _));
    }

    private static Made From(JsonElement created)
    {
        return new Made(created.GetProperty("id").GetString()!, created.GetProperty("name").GetString()!, created.GetProperty("firstMemberId").GetString()!, created.GetProperty("token").GetString()!);
    }

    private static JsonElement Tenant(JsonElement[] tenants, string id)
    {
        return tenants.Single(entry => entry.GetProperty("id").GetString() == id);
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

    private sealed record Made(string Id, string Name, string FirstMemberId, string Token);

    #endregion
}
