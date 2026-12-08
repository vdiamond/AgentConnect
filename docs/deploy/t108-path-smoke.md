# T-108 path smoke check

The release and deploy owner runs this check after each deploy of the REST API, through the deployed ingress. It is specification v12, section 8 (OQ-82a) and T-108.

The script is `docs/deploy/t108-path-smoke.sh`. `dotnet test` does not run it. An xUnit case carries the `T-108` trait and stays skipped unless `AGENTCONNECT_T108=1`. That case then runs this script. A normal test run leaves the variable unset.

## Environment

The script reads two values and nothing else secret:

| Variable | Purpose |
| --- | --- |
| `AGENTCONNECT_REST_BASE_URL` | REST API origin, for example `https://the-deployed-api`. No path, no trailing slash required. |
| `AGENTCONNECT_ADMIN_KEY` | Platform admin key. Sent only as `X-Admin-Key`. |

If either variable is unset, the script prints `T-108 skipped` and exits 0. It does not call the API. A deploy run is a run that prints `T-108 passed`. When `AGENTCONNECT_T108=1` and either variable is missing, the script exits non-zero instead of skipping.

The script needs `bash`, `curl`, and `python3`. It creates a disposable smoke Tenant, Workspace, List, Item, and extra Member. Their ids are random. It deletes that Tenant at the end with `DELETE /tenants/{id}` and the admin key.

It does not print tokens or keys. Header values live in a private temporary directory that the script removes before it exits.

## Calls

The calls are raw (`curl --path-as-is`):

- `DELETE /workspaces/{w}/lists/{listId}/items/..`
- `DELETE /workspaces/{w}/lists/{listId}/items/%2e%2e`
- The same two calls with the literal segment `items` sent as `ITEMS`
- `DELETE /members/{email}/token/..` for the extra Member
- `DELETE /workspaces/{w}/..` for the smoke Workspace
- `DELETE /tenants/{id}/..` for the smoke Tenant, with the platform admin key

The bearer token is the smoke TenantOwner token returned when the Tenant is created. The script does not read a token from the environment.

## Pass and fail

Pass: every call returns a non-2xx status, and the smoke Tenant, Workspace, List, Item, and Member are unchanged. The script compares a GET of each fixture from before the calls with a GET from after:

- the smoke Tenant's entry in `GET /tenants` (admin key)
- the smoke Workspace in `GET /workspaces`
- the smoke List in `GET /workspaces/{w}/lists`
- the smoke Item from `GET /workspaces/{w}/lists/{listId}/items/{itemId}`
- the smoke Member in `GET /members`

This passes whether the app receives the collapsed form (`400` `itemId: invalid`) or the uncollapsed dot segment.

Fail: any call returns 2xx, or any fixture is deleted or changed. That is the case where the ingress strips the trailing slash and the parent route is reached. The script exits non-zero. The release and deploy owner holds the release: no further rollout, and the result goes to Victor.

```bash
export AGENTCONNECT_REST_BASE_URL="https://the-deployed-api"
export AGENTCONNECT_ADMIN_KEY="the-admin-key"
docs/deploy/t108-path-smoke.sh
```
