#!/usr/bin/env bash
# T-108 deploy smoke check (AgentConnect specification v12, section 8, OQ-82a).
# Run by the release and deploy owner after each deploy, through the deployed REST ingress.
# Skips unless AGENTCONNECT_REST_BASE_URL and AGENTCONNECT_ADMIN_KEY are set.
# Does not print tokens or keys. Exits non-zero on failure.
set -euo pipefail

if [[ -z "${AGENTCONNECT_REST_BASE_URL:-}" || -z "${AGENTCONNECT_ADMIN_KEY:-}" ]]; then
    if [[ "${AGENTCONNECT_T108:-}" == "1" ]]; then
        echo "T-108 failed: AGENTCONNECT_T108=1 requires AGENTCONNECT_REST_BASE_URL and AGENTCONNECT_ADMIN_KEY." >&2
        exit 1
    fi
    echo "T-108 skipped: set AGENTCONNECT_REST_BASE_URL and AGENTCONNECT_ADMIN_KEY." >&2
    exit 0
fi

if ! command -v curl >/dev/null 2>&1; then
    echo "T-108 failed: curl is required." >&2
    exit 1
fi
if ! command -v python3 >/dev/null 2>&1; then
    echo "T-108 failed: python3 is required." >&2
    exit 1
fi

BASE="${AGENTCONNECT_REST_BASE_URL%/}"
case "$BASE" in
    http://*|https://*)
        ;;
    *)
        echo "T-108 failed: AGENTCONNECT_REST_BASE_URL must start with http:// or https://." >&2
        exit 1
        ;;
esac
case "$BASE" in
    *\"*|*\\*|*[[:space:]]*)
        echo "T-108 failed: AGENTCONNECT_REST_BASE_URL cannot contain quotes, backslashes, or whitespace." >&2
        exit 1
        ;;
esac

umask 077
WORKDIR=$(mktemp -d)
TENANT_ID=""
FAILED=0
FINISHED=0
CALLS=0

finish() {
    if [[ "$FINISHED" -eq 1 ]]; then
        return
    fi
    FINISHED=1
    if [[ -n "${TENANT_ID:-}" && -f "$WORKDIR/admin.cfg" ]]; then
        local code
        if ! code=$(curl -sS --config "$WORKDIR/admin.cfg" -o /dev/null -w "%{http_code}" -X DELETE -- "${BASE}/tenants/${TENANT_ID}"); then
            code="000"
        fi
        if [[ "$code" != "200" ]]; then
            echo "T-108 failed: cleanup DELETE /tenants/{id} returned ${code}" >&2
            FAILED=1
        fi
        TENANT_ID=""
    fi
    rm -rf "$WORKDIR"
}
trap finish EXIT

cat > "$WORKDIR/tool.py" <<'PY'
import json
import os
import sys
from urllib.parse import quote


def curl_header(name, value):
    if value is None or value == "":
        raise SystemExit("T-108 failed: a required header value is empty")
    if "\n" in value or "\r" in value:
        raise SystemExit("T-108 failed: a header value contains a line break")
    escaped = value.replace("\\", "\\\\").replace('"', '\\"')
    return 'header = "%s: %s"\n' % (name, escaped)


def write_header(path, name, value):
    with open(path, "w", encoding="utf-8") as handle:
        handle.write(curl_header(name, value))


def load(path):
    with open(path, encoding="utf-8") as handle:
        return json.load(handle)


def dump(path, value):
    with open(path, "w", encoding="utf-8") as handle:
        json.dump(value, handle, sort_keys=True, separators=(",", ":"), ensure_ascii=False)


def main():
    command = sys.argv[1]
    if command == "admin-config":
        write_header(sys.argv[2], "X-Admin-Key", os.environ.get("AGENTCONNECT_ADMIN_KEY", ""))
        return
    if command == "tenant-created":
        doc = load(sys.argv[2])
        if "id" not in doc or "token" not in doc:
            raise SystemExit("T-108 failed: tenant create omitted id or token")
        with open(sys.argv[3], "w", encoding="utf-8") as handle:
            handle.write(doc["id"])
        write_header(sys.argv[4], "Authorization", "Bearer " + doc["token"])
        return
    if command == "id":
        doc = load(sys.argv[2])
        if "id" not in doc:
            raise SystemExit("T-108 failed: response omitted id")
        with open(sys.argv[3], "w", encoding="utf-8") as handle:
            handle.write(doc["id"])
        return
    if command == "body":
        dump(sys.argv[3], load(sys.argv[2]))
        return
    if command == "entry":
        doc = load(sys.argv[2])
        array_name, field, value, out_path, original = sys.argv[3], sys.argv[4], sys.argv[5], sys.argv[6], sys.argv[7]
        rows = doc.get(array_name)
        if not isinstance(rows, list):
            raise SystemExit("T-108 failed: list response has no array")
        for item in rows:
            if isinstance(item, dict) and item.get(field) == value:
                dump(out_path, item)
                print("FOUND")
                return
        continuation = doc.get("continuation")
        if isinstance(continuation, str) and continuation != "":
            with open(sys.argv[8], "w", encoding="utf-8") as handle:
                handle.write(original + "?continuation=" + quote(continuation, safe=""))
            print("NEXT")
            return
        print("MISSING")
        return
    raise SystemExit("T-108 failed: unknown helper command")


if __name__ == "__main__":
    main()
PY

python3 "$WORKDIR/tool.py" admin-config "$WORKDIR/admin.cfg"
chmod 600 "$WORKDIR/admin.cfg"

suffix=$(python3 -c 'import uuid; print(uuid.uuid4().hex[:12])')
OWNER_EMAIL="smoke-owner-${suffix}@example.com"
MEMBER_EMAIL="smoke-member-${suffix}@example.com"
ITEM_ID="smoke-item-${suffix}"

cat > "$WORKDIR/tenant.json" <<EOF
{"name":"Smoke Tenant","email":"${OWNER_EMAIL}"}
EOF

request() {
    local config="$1"
    local method="$2"
    local path="$3"
    local body="$4"
    local out="$5"
    local code
    if [[ -n "$body" ]]; then
        if ! code=$(curl -sS --config "$config" -H "Content-Type: application/json" --data-binary @"$body" -o "$out" -w "%{http_code}" -X "$method" -- "${BASE}${path}"); then
            echo "T-108 failed: ${method} ${path} could not be sent" >&2
            return 1
        fi
    else
        if ! code=$(curl -sS --config "$config" -o "$out" -w "%{http_code}" -X "$method" -- "${BASE}${path}"); then
            echo "T-108 failed: ${method} ${path} could not be sent" >&2
            return 1
        fi
    fi
    if [[ "$code" != "200" ]]; then
        echo "T-108 failed: ${method} ${path} returned ${code}" >&2
        return 1
    fi
}

request "$WORKDIR/admin.cfg" POST /tenants "$WORKDIR/tenant.json" "$WORKDIR/created.json"
python3 "$WORKDIR/tool.py" tenant-created "$WORKDIR/created.json" "$WORKDIR/tenant-id" "$WORKDIR/owner.cfg"
rm -f "$WORKDIR/created.json"
chmod 600 "$WORKDIR/owner.cfg"
TENANT_ID=$(cat "$WORKDIR/tenant-id")

cat > "$WORKDIR/workspace.json" <<EOF
{"name":"Smoke Workspace","members":[{"email":"${OWNER_EMAIL}","role":"WorkspaceOwner"}]}
EOF
request "$WORKDIR/owner.cfg" POST /workspaces "$WORKDIR/workspace.json" "$WORKDIR/workspace-created.json"
python3 "$WORKDIR/tool.py" id "$WORKDIR/workspace-created.json" "$WORKDIR/workspace-id"
rm -f "$WORKDIR/workspace-created.json"
WORKSPACE_ID=$(cat "$WORKDIR/workspace-id")

cat > "$WORKDIR/list.json" <<'EOF'
{"name":"Smoke List","schema":{"properties":[{"name":"title","type":"String","required":true}]}}
EOF
request "$WORKDIR/owner.cfg" POST "/workspaces/${WORKSPACE_ID}/lists" "$WORKDIR/list.json" "$WORKDIR/list-created.json"
python3 "$WORKDIR/tool.py" id "$WORKDIR/list-created.json" "$WORKDIR/list-id"
rm -f "$WORKDIR/list-created.json"
LIST_ID=$(cat "$WORKDIR/list-id")

cat > "$WORKDIR/item.json" <<'EOF'
{"title":"smoke"}
EOF
request "$WORKDIR/owner.cfg" PUT "/workspaces/${WORKSPACE_ID}/lists/${LIST_ID}/items/${ITEM_ID}" "$WORKDIR/item.json" "$WORKDIR/item-created.json"
rm -f "$WORKDIR/item-created.json"

cat > "$WORKDIR/member.json" <<EOF
{"email":"${MEMBER_EMAIL}"}
EOF
request "$WORKDIR/owner.cfg" POST /members "$WORKDIR/member.json" "$WORKDIR/member-created.json"
rm -f "$WORKDIR/member-created.json"

capture_entry() {
    local config="$1"
    local path="$2"
    local array_name="$3"
    local field="$4"
    local value="$5"
    local out="$6"
    local current="$path"
    local attempt
    for attempt in 1 2 3 4 5 6 7 8 9 10 11 12 13 14 15 16 17 18 19 20; do
        local code
        if ! code=$(curl -sS --config "$config" -o "$WORKDIR/page.json" -w "%{http_code}" -- "${BASE}${current}"); then
            echo "T-108 failed: GET ${path} could not be sent" >&2
            return 1
        fi
        if [[ "$code" != "200" ]]; then
            echo "T-108 failed: GET ${path} returned ${code}" >&2
            return 1
        fi
        local result
        result=$(python3 "$WORKDIR/tool.py" entry "$WORKDIR/page.json" "$array_name" "$field" "$value" "$out" "$path" "$WORKDIR/next.txt")
        if [[ "$result" == "FOUND" ]]; then
            return 0
        fi
        if [[ "$result" == "NEXT" ]]; then
            current=$(cat "$WORKDIR/next.txt")
            continue
        fi
        echo "T-108 failed: GET ${path} has no smoke fixture entry" >&2
        return 1
    done
    echo "T-108 failed: GET ${path} did not return the smoke fixture" >&2
    return 1
}

capture_body() {
    local config="$1"
    local path="$2"
    local out="$3"
    local code
    if ! code=$(curl -sS --config "$config" -o "$WORKDIR/page.json" -w "%{http_code}" -- "${BASE}${path}"); then
        echo "T-108 failed: GET ${path} could not be sent" >&2
        return 1
    fi
    if [[ "$code" != "200" ]]; then
        echo "T-108 failed: GET ${path} returned ${code}" >&2
        return 1
    fi
    python3 "$WORKDIR/tool.py" body "$WORKDIR/page.json" "$out"
}

snapshot() {
    local label="$1"
    capture_entry "$WORKDIR/admin.cfg" /tenants tenants id "$TENANT_ID" "$WORKDIR/tenant-${label}.json"
    capture_entry "$WORKDIR/owner.cfg" /workspaces workspaces id "$WORKSPACE_ID" "$WORKDIR/workspace-${label}.json"
    capture_entry "$WORKDIR/owner.cfg" "/workspaces/${WORKSPACE_ID}/lists" lists id "$LIST_ID" "$WORKDIR/list-${label}.json"
    capture_body "$WORKDIR/owner.cfg" "/workspaces/${WORKSPACE_ID}/lists/${LIST_ID}/items/${ITEM_ID}" "$WORKDIR/item-${label}.json"
    capture_entry "$WORKDIR/owner.cfg" /members members email "$MEMBER_EMAIL" "$WORKDIR/member-${label}.json"
}

snapshot before

raw_delete() {
    local path="$1"
    local auth="$2"
    local cfg="$WORKDIR/call.cfg"
    {
        echo "path-as-is"
        echo "silent"
        echo "show-error"
        echo "request = \"DELETE\""
        echo "output = \"/dev/null\""
        echo "write-out = \"%{http_code}\""
        printf 'url = "%s%s"\n' "$BASE" "$path"
        if [[ "$auth" == "admin" ]]; then
            cat "$WORKDIR/admin.cfg"
        else
            cat "$WORKDIR/owner.cfg"
        fi
    } > "$cfg"
    chmod 600 "$cfg"
    local code
    if ! code=$(curl --path-as-is --config "$cfg"); then
        echo "T-108 failed: DELETE ${path} could not be sent" >&2
        FAILED=1
        return
    fi
    CALLS=$((CALLS + 1))
    if [[ ! "$code" =~ ^[0-9]{3}$ ]]; then
        echo "T-108 failed: DELETE ${path} returned no status" >&2
        FAILED=1
        return
    fi
    if [[ "$code" =~ ^2 ]]; then
        echo "T-108 failed: DELETE ${path} returned ${code}" >&2
        FAILED=1
    fi
}

raw_delete "/workspaces/${WORKSPACE_ID}/lists/${LIST_ID}/items/.." owner
raw_delete "/workspaces/${WORKSPACE_ID}/lists/${LIST_ID}/items/%2e%2e" owner
raw_delete "/workspaces/${WORKSPACE_ID}/lists/${LIST_ID}/ITEMS/.." owner
raw_delete "/workspaces/${WORKSPACE_ID}/lists/${LIST_ID}/ITEMS/%2e%2e" owner
raw_delete "/members/${MEMBER_EMAIL}/token/.." owner
raw_delete "/workspaces/${WORKSPACE_ID}/.." owner
raw_delete "/tenants/${TENANT_ID}/.." admin

snapshot after

compare_fixture() {
    local name="$1"
    if ! cmp -s "$WORKDIR/${name}-before.json" "$WORKDIR/${name}-after.json"; then
        echo "T-108 failed: smoke ${name} changed" >&2
        FAILED=1
    fi
}

compare_fixture tenant
compare_fixture workspace
compare_fixture list
compare_fixture item
compare_fixture member

if [[ "$FAILED" -ne 0 ]]; then
    exit 1
fi

trap - EXIT
finish
if [[ "$FAILED" -ne 0 ]]; then
    exit 1
fi
echo "T-108 passed: ${CALLS} calls returned non-2xx and the smoke fixtures were unchanged."
