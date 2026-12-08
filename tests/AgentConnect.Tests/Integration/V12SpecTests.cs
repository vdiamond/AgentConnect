extern alias ApiHost;

using System.Diagnostics;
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

/// <summary>Acceptance cases added by specification v12.</summary>
[Collection("platform")]
public sealed class V12SpecTests
{
    private const string SchemaTitle = """{"properties":[{"name":"title","type":"String","required":true}]}""";

    /// <summary>Initializes a new instance of the <see cref="V12SpecTests"/> class.</summary>
    /// <param name="platform">The shared platform. This case starts its own host.</param>
    public V12SpecTests(PlatformFixture platform)
    {
        ArgumentNullException.ThrowIfNull(platform);
    }

    /// <summary>
    /// T-107. A trailing slash right after a Member email is rejected. The same Member's routes without that slash still run.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    [Trait("T", "T-107")]
    public async Task MemberCollapsedTrailingSlash_DoesNotReadOrChangeTheMember()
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
            var ownerEmail = "owner-" + Guid.NewGuid().ToString("N")[..8] + "@example.com";
            var memberEmail = "member-" + Guid.NewGuid().ToString("N")[..8] + "@example.com";
            var created = await SendAsync(client, HttpMethod.Post, "/tenants", new { name = "Members", email = ownerEmail }, PlatformFixture.AdminKey);
            Assert.Equal(200, created.Status);
            var made = Json(created.Body);
            var tenantId = made.GetProperty("id").GetString()!;
            var token = made.GetProperty("token").GetString()!;
            var workspace = Json((await SendAsync(client, HttpMethod.Post, "/workspaces", new { name = "Ops", members = new[] { new { email = ownerEmail, role = "WorkspaceOwner" } } }, null, token)).Body).GetProperty("id").GetString()!;
            var list = Json((await SendAsync(client, HttpMethod.Post, "/workspaces/" + workspace + "/lists", new { name = "Tasks", schema = JsonDocument.Parse(SchemaTitle).RootElement }, null, token)).Body).GetProperty("id").GetString()!;
            Assert.Equal(200, (await SendAsync(client, HttpMethod.Post, "/members", new { email = memberEmail }, null, token)).Status);
            Assert.Equal(200, (await SendAsync(client, HttpMethod.Post, "/workspaces/" + workspace + "/members", new { email = memberEmail, role = "WorkspaceWrite" }, null, token)).Status);
            var before = await ReadMemberAsync(database, tenantId, memberEmail);
            Assert.Contains(workspace + "=Write", before.Roles, StringComparison.Ordinal);
            var beforeWorkspace = await ((IWorkspaceRepository)database).GetAsync(tenantId, workspace, CancellationToken.None);
            var beforeList = await database.GetAsync(tenantId, workspace, list, CancellationToken.None);

            var reads = 0;
            database.AfterTenantRead = () => reads++;
            database.AfterMemberRead = () => reads++;
            database.AfterWorkspaceRead = () => reads++;
            database.AfterListRead = () => reads++;
            try
            {
                HttpMethod[] memberMethods = [HttpMethod.Delete, HttpMethod.Post, HttpMethod.Put];
                string[] memberPaths =
                [
                    "/members/" + memberEmail + "/",
                    "/MEMBERS/" + memberEmail + "/",
                    "/%6Dembers/" + memberEmail + "/",
                    "/members/" + memberEmail + "/?x=1",
                ];
                foreach (var path in memberPaths)
                {
                    foreach (var method in memberMethods)
                    {
                        await AssertRejectedAsync(client, method, path, token, () => reads);
                    }
                }

                HttpMethod[] workspaceMethods = [HttpMethod.Delete, HttpMethod.Patch];
                string[] workspacePaths =
                [
                    "/workspaces/" + workspace + "/members/" + memberEmail + "/",
                    "/workspaces/" + workspace + "/MEMBERS/" + memberEmail + "/",
                    "/workspaces/" + workspace + "/%6Dembers/" + memberEmail + "/",
                    "/workspaces/" + workspace + "/members/" + memberEmail + "/?role=Read",
                ];
                foreach (var path in workspacePaths)
                {
                    foreach (var method in workspaceMethods)
                    {
                        await AssertRejectedAsync(client, method, path, token, () => reads);
                    }
                }

                foreach (var method in memberMethods)
                {
                    var absolute = await SendAbsoluteFormAsync(client.BaseAddress!, method, "/members/" + memberEmail + "/", BodyFor(method), token);
                    Assert.True(absolute.Status == 400 && Error(absolute.Body) == "itemId: invalid", "absolute-form " + method.Method + " -> " + absolute.Status + " " + absolute.Body);
                    Assert.True(reads == 0, "absolute-form " + method.Method + " read stored data");
                }

                foreach (var method in workspaceMethods)
                {
                    var absolute = await SendAbsoluteFormAsync(client.BaseAddress!, method, "/workspaces/" + workspace + "/members/" + memberEmail + "/", BodyFor(method), token);
                    Assert.True(absolute.Status == 400 && Error(absolute.Body) == "itemId: invalid", "absolute-form " + method.Method + " -> " + absolute.Status + " " + absolute.Body);
                    Assert.True(reads == 0, "absolute-form " + method.Method + " read stored data");
                }

                (HttpMethod Method, string Path)[] rawDots =
                [
                    (HttpMethod.Delete, "/members/" + memberEmail + "/token/.."),
                    (HttpMethod.Delete, "/members/" + memberEmail + "/.."),
                    (HttpMethod.Delete, "/members/" + memberEmail + "/%2e%2e"),
                    (HttpMethod.Post, "/members/" + memberEmail + "/send-invitation/.."),
                    (HttpMethod.Put, "/members/" + memberEmail + "/tenant-owner/.."),
                    (HttpMethod.Delete, "/workspaces/" + workspace + "/members/" + memberEmail + "/.."),
                ];
                foreach (var call in rawDots)
                {
                    await AssertRejectedAsync(client, call.Method, call.Path, token, () => reads);
                }
            }
            finally
            {
                database.AfterTenantRead = null;
                database.AfterMemberRead = null;
                database.AfterWorkspaceRead = null;
                database.AfterListRead = null;
            }

            Assert.Equal(before, await ReadMemberAsync(database, tenantId, memberEmail));
            var workspaceAfter = await ((IWorkspaceRepository)database).GetAsync(tenantId, workspace, CancellationToken.None);
            Assert.Equal("Ops", workspaceAfter!.Name);
            Assert.Null(workspaceAfter.DeletedAt);
            Assert.Equal(beforeWorkspace!.Name, workspaceAfter.Name);
            var listAfter = await database.GetAsync(tenantId, workspace, list, CancellationToken.None);
            Assert.Equal(beforeList!.Name, listAfter!.Name);
            Assert.Equal(beforeList.SchemaVersion, listAfter.SchemaVersion);
            Assert.Null(listAfter.DeletedAt);

            await AssertCollectionAsync(client, "/members/", "/members", token, memberEmail);
            await AssertCollectionAsync(client, "/workspaces/", "/workspaces", token, "Ops");
            await AssertCollectionAsync(client, "/workspaces/" + workspace + "/lists/", "/workspaces/" + workspace + "/lists", token, "Tasks");

            var doubledMember = await SendRawAsync(client, HttpMethod.Delete, "/members//" + memberEmail, null, token);
            Assert.Equal(404, doubledMember.Status);
            var doubledRole = await SendRawAsync(client, HttpMethod.Delete, "/workspaces/" + workspace + "//members/" + memberEmail, null, token);
            Assert.Equal(404, doubledRole.Status);
            Assert.Equal(before, await ReadMemberAsync(database, tenantId, memberEmail));

            // FR-45 rejects a trailing slash right after the Member email. T-107 also writes
            // send-invitation/, tenant-owner/, token/regenerate/, and token/send/ with the slash
            // after the literal sub-path. That spelling is not the collapsed form, so those paths are not rejected.
            var invited = await SendAsync(client, HttpMethod.Post, "/members/" + Uri.EscapeDataString(memberEmail) + "/send-invitation", new { }, null, token);
            Assert.Equal(200, invited.Status);
            Assert.True(Json(invited.Body).GetProperty("emailSent").GetBoolean());
            var ownerFlag = await SendAsync(client, HttpMethod.Put, "/members/" + Uri.EscapeDataString(memberEmail) + "/tenant-owner", new { isTenantOwner = true }, null, token);
            Assert.Equal(200, ownerFlag.Status);
            Assert.True(Json(ownerFlag.Body).GetProperty("isTenantOwner").GetBoolean());
            var sent = await SendAsync(client, HttpMethod.Post, "/members/" + Uri.EscapeDataString(memberEmail) + "/token/send", new { }, null, token);
            Assert.Equal(200, sent.Status);
            Assert.True(Json(sent.Body).GetProperty("emailSent").GetBoolean());
            var regenerated = await SendAsync(client, HttpMethod.Post, "/members/" + Uri.EscapeDataString(memberEmail) + "/token/regenerate", new { }, null, token);
            Assert.Equal(200, regenerated.Status);
            var regeneratedBody = Json(regenerated.Body);
            Assert.True(regeneratedBody.GetProperty("token").GetString()!.Length > 0);
            Assert.Equal(JsonValueKind.String, regeneratedBody.GetProperty("lastTokenIssued").ValueKind);
            var patched = await SendAsync(client, HttpMethod.Patch, "/workspaces/" + workspace + "/members/" + Uri.EscapeDataString(memberEmail), new { role = "WorkspaceRead" }, null, token);
            Assert.Equal(200, patched.Status);
            Assert.Equal("WorkspaceRead", Json(patched.Body).GetProperty("role").GetString());
            var removed = await SendAsync(client, HttpMethod.Delete, "/workspaces/" + workspace + "/members/" + Uri.EscapeDataString(memberEmail), null, null, token);
            Assert.Equal(200, removed.Status);
            Assert.True(Json(removed.Body).GetProperty("deleted").GetBoolean());
            var deleted = await SendAsync(client, HttpMethod.Delete, "/members/" + Uri.EscapeDataString(memberEmail), null, null, token);
            Assert.Equal(200, deleted.Status);
            Assert.True(Json(deleted.Body).GetProperty("deleted").GetBoolean());
            Assert.Null(await database.FindByEmailAsync(tenantId, memberEmail, CancellationToken.None));
            var owner = await database.FindByEmailAsync(tenantId, ownerEmail, CancellationToken.None);
            Assert.NotNull(owner);
            Assert.True(owner.IsTenantOwner);
            Assert.Equal("Ops", (await ((IWorkspaceRepository)database).GetAsync(tenantId, workspace, CancellationToken.None))!.Name);
        }
        finally
        {
            await api.DisposeAsync();
        }
    }

    /// <summary>
    /// T-108 is the deploy smoke check. It does not run unless <c>AGENTCONNECT_T108</c> is <c>1</c>.
    /// </summary>
    /// <returns>A task.</returns>
    [T108Fact]
    [Trait("T", "T-108")]
    public async Task DeploySmokeCheck_SkipsUnlessOptedIn()
    {
        var baseUrl = Environment.GetEnvironmentVariable("AGENTCONNECT_REST_BASE_URL");
        var adminKey = Environment.GetEnvironmentVariable("AGENTCONNECT_ADMIN_KEY");
        if (string.IsNullOrEmpty(baseUrl))
        {
            Assert.Fail("AGENTCONNECT_REST_BASE_URL is required when AGENTCONNECT_T108=1.");
        }

        if (string.IsNullOrEmpty(adminKey))
        {
            Assert.Fail("AGENTCONNECT_ADMIN_KEY is required when AGENTCONNECT_T108=1.");
        }
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "AgentConnect.slnx")))
        {
            root = root.Parent;
        }

        Assert.NotNull(root);
        var script = Path.Combine(root.FullName, "docs", "deploy", "t108-path-smoke.sh");
        var start = new ProcessStartInfo
        {
            FileName = "bash",
            WorkingDirectory = root.FullName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(script);
        using var process = Process.Start(start);
        Assert.NotNull(process);
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        var finished = process.WaitForExit(TimeSpan.FromMinutes(2));
        if (!finished)
        {
            process.Kill(entireProcessTree: true);
        }

        var output = await stdoutTask + await stderrTask;
        Assert.True(finished, "T-108 script did not finish.");
        Assert.DoesNotContain("Bearer ", output, StringComparison.Ordinal);
        if (output.Contains(adminKey, StringComparison.Ordinal))
        {
            Assert.Fail("T-108 output contains the admin key.");
        }

        Assert.Equal(0, process.ExitCode);
        Assert.Contains("T-108 passed", output, StringComparison.Ordinal);
    }

    #region private

    private static async Task AssertRejectedAsync(HttpClient client, HttpMethod method, string path, string token, Func<int> reads)
    {
        var response = await SendRawAsync(client, method, path, BodyFor(method), token);
        Assert.True(response.Status == 400 && Error(response.Body) == "itemId: invalid", method.Method + " " + path + " -> " + response.Status + " " + response.Body);
        Assert.True(reads() == 0, method.Method + " " + path + " read stored data");
    }

    private static async Task AssertCollectionAsync(HttpClient client, string withSlash, string plain, string token, string needle)
    {
        var slash = await SendRawAsync(client, HttpMethod.Get, withSlash, null, token);
        var bare = await SendRawAsync(client, HttpMethod.Get, plain, null, token);
        Assert.True(slash.Status == 200, withSlash + " -> " + slash.Status + " " + slash.Body);
        Assert.True(bare.Status == 200, plain + " -> " + bare.Status + " " + bare.Body);
        Assert.True(JsonElement.DeepEquals(Json(slash.Body), Json(bare.Body)));
        Assert.Contains(needle, slash.Body, StringComparison.Ordinal);
    }

    private static string? BodyFor(HttpMethod method)
    {
        if (method == HttpMethod.Post)
        {
            return "{}";
        }

        if (method == HttpMethod.Put)
        {
            return """{"isTenantOwner":true}""";
        }

        if (method == HttpMethod.Patch)
        {
            return """{"role":"WorkspaceRead"}""";
        }

        return null;
    }

    private static async Task<MemberSnapshot> ReadMemberAsync(MemoryDatabase database, string tenantId, string email)
    {
        var member = await database.FindByEmailAsync(tenantId, email, CancellationToken.None);
        Assert.NotNull(member);
        var roles = string.Join(
            ",",
            member.WorkspaceRoles.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key + "=" + pair.Value));
        return new MemberSnapshot(
            member.Id,
            member.Email,
            member.TokenHash,
            member.TokenEncrypted,
            member.IsTenantOwner,
            member.InvitationSent,
            member.LastTokenIssued,
            member.LastTokenSent,
            roles);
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

    private static async Task<(int Status, string Body)> SendAbsoluteFormAsync(Uri baseUri, HttpMethod method, string path, string? json, string? token)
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

    private static JsonElement Json(string body)
    {
        using var document = JsonDocument.Parse(body);
        return document.RootElement.Clone();
    }

    private static string Error(string body)
    {
        return Json(body).GetProperty("error").GetString() ?? "";
    }

    private sealed record MemberSnapshot(
        string Id,
        string Email,
        string TokenHash,
        string TokenEncrypted,
        bool IsTenantOwner,
        bool InvitationSent,
        DateTimeOffset LastTokenIssued,
        DateTimeOffset? LastTokenSent,
        string Roles);

    /// <summary>Skips T-108 unless <c>AGENTCONNECT_T108</c> is <c>1</c>.</summary>
    private sealed class T108FactAttribute : FactAttribute
    {
        public T108FactAttribute()
        {
            if (!string.Equals(Environment.GetEnvironmentVariable("AGENTCONNECT_T108"), "1", StringComparison.Ordinal))
            {
                Skip = "T-108 is the deploy smoke check in docs/deploy/t108-path-smoke.sh. Set AGENTCONNECT_T108=1 to run it.";
            }
        }
    }

    #endregion
}
