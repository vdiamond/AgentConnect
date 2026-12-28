# AgentConnect

Multi-tenant workspace for agents and people. Agents use the MCP server. People and other systems use the REST API. Both hosts call the same C# libraries. Data is stored in Cosmos DB. This repository implements AgentConnect specification v13. The MCP server exposes 18 tools. The REST API exposes 33 endpoints.

Guidance for Cursor agents is in [AGENTS.md](AGENTS.md).

## Layout

- `src/AgentConnect.Core` — permissions, validation, paging, query parsing, tokens, email text, errors
- `src/AgentConnect.Application` — the shared use cases
- `src/AgentConnect.Data.Cosmos` — Cosmos DB containers from section 5
- `src/AgentConnect.Data.Memory` — in-memory store with the same interfaces
- `src/AgentConnect.Email` — Azure Communication Services Email
- `src/AgentConnect.Audit` — Application Insights custom events, excluded from sampling
- `src/AgentConnect.Composition` — wires the shared services for the REST API, MCP server, and deletion job (`AgentConnectBuilder.cs`, `CallerMiddleware.cs`)
- `src/AgentConnect.Api` — REST API
- `src/AgentConnect.Mcp` — MCP Streamable HTTP server, stateless, at `/mcp`
- `src/AgentConnect.DeletionJob` — one run of background deletion
- `external/EasyJsonSchema` — submodule, spec v24, commit `602b1a3bb4cfcc24d86c37cf6b222f64be3f938a`
- `tests/AgentConnect.Tests` — unit and integration tests. Each spec case is marked with a `T` trait (`T-1` … `T-118`)

## Build and test

The SDK is pinned in `global.json` to `10.0.404`. `src/AgentConnect.Core` project-references the `external/EasyJsonSchema` submodule, so clone with `git clone --recurse-submodules https://github.com/vdiamond/AgentConnect.git` (or run `git submodule update --init` when that directory is empty).

```bash
dotnet build AgentConnect.slnx
dotnet test AgentConnect.slnx
```

Tests do not call Azure. They use the in-memory store and a fake email sender. The last run passed 90 tests and skipped 8: seven `cosmos-emulator` tests, which run against the Cosmos DB emulator when both `AGENTCONNECT_COSMOS_ENDPOINT` and `AGENTCONNECT_COSMOS_KEY` are set, and T-108, which stays skipped unless `AGENTCONNECT_T108=1`. Those emulator tests create the section 5 containers on that account. This environment has no emulator, so they skip.

## Configuration

Secrets are environment variables or Container Apps secrets. Do not put them in source.

| Variable | Purpose |
|---|---|
| `AgentConnect__AdminKey` | Platform admin key (`X-Admin-Key`) |
| `AgentConnect__TokenEncryptionKey` | Base64 32-byte key for stored tokens |
| `AgentConnect__McpServerUrl` | MCP URL included in emails |
| `AgentConnect__RestApiUrl` | REST URL included in emails |
| `AgentConnect__DataProvider` | `Cosmos` or `Memory`. `Memory` is refused when the environment is Production |
| `AgentConnect__ConcurrencyRetries` | ETag retries for Tenant, Member, Workspace, and List writes. Default 3 |
| `AgentConnect__Cosmos__Endpoint` | Cosmos account endpoint (managed identity) |
| `AGENTCONNECT_COSMOS_ENDPOINT` | Emulator endpoint for the Cosmos integration tests |
| `AGENTCONNECT_COSMOS_KEY` | Emulator account key. Used only when the endpoint host is `localhost`, `127.0.0.1`, or `::1` and the environment is set to a value other than Production. Otherwise the client uses managed identity |
| `AgentConnect__Cosmos__Database` | Database name |
| `AgentConnect__Email__Endpoint` | Azure Communication Services endpoint |
| `AgentConnect__Email__SenderAddress` | Sender on `azure4smb.com` |
| `AgentConnect__ApplicationInsights__ConnectionString` | Audit and telemetry |

Cosmos and email access use `ManagedIdentityCredential` for the system-assigned identity. The emulator key is read only from `AGENTCONNECT_COSMOS_KEY` and is never committed. It is used only for a loopback endpoint outside Production, as in the table above. Queries that order by two properties need composite indexes (`created`+`id` on Tenants; `created`+`id`, `isTenantOwner`+`id`, and `invitationSent`+`id` on Members; `updated`+`id`, `name`+`id`, and `created`+`id` on Workspaces; `updated`+`id`, `name`+`id`, `schemaVersion`+`id`, and `created`+`id` on Lists; `updated`+`id` on Items). From v13 the Member `id` is the trimmed, lower-case email, so the former Members `/emailLower`+`/id` composite index is no longer required. Members, Workspaces, and Lists have no unique key: Member uniqueness is the document `id`, and Workspace and List names need not be unique. Cosmos DB unique key policies cannot be changed in place, so existing Members, Workspaces, and Lists containers must be recreated for v13. Tenants and Items have no unique key. The emulator tests create those containers and indexes. The application does not create Azure resources.

## License

MIT. See [LICENSE](LICENSE).

