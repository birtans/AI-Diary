# AI Diary MCP Server

A [Model Context Protocol](https://modelcontextprotocol.io) server for the AI
Diary, so any MCP-capable assistant (Claude Desktop, OpenClaw, etc.) can search
and read the diary over the user's own identity.

It is a **pure API client**: it talks to the existing `AiDiary.Api` over HTTP
and nowhere else. No database access, no storage access, no master key, no
API changes. Tenant isolation stays exactly where the build specification puts
it — server-side, derived from the token's `sub` claim.

**Read-only by design.** The tools search, list and read. Writing is
deliberately absent: the build specification is emphatic that agents propose
and never write, and a diary is not the place to experiment with write paths.

## Tools

| Tool | Arguments | Returns |
| --- | --- | --- |
| `search_notes` | `query`, optional `date_from`, `date_to`, `limit` | Matching notes: id, entry date, title, excerpt, score |
| `list_notes` | optional `deleted`, `limit` | Note list, newest entry date first: id, title, date, version |
| `read_note` | `id` | Metadata header + the full decrypted Markdown body |

`read_note` follows the app's own read path: the API returns a presigned URL
and the unwrapped data key, the server fetches the ciphertext from object
storage and decrypts it locally with `AiDiary.Crypto` (`FileEnvelope.Open`),
then strips the frontmatter. The bearer token is never sent to the storage
endpoint — the presigned signature is that request's only credential.

## Authentication: Keycloak device flow

The API only trusts Keycloak-issued JWTs, so the server authenticates with the
OAuth 2.0 **Device Authorization Grant** (RFC 8628) — the flow built for
clients without a good browser. No secret is stored, no API change is needed,
and the token carries the same audience and realm roles as the SPA's.

One-time Keycloak setup (admin console):

1. Open **Clients → `diary-web` → Advanced** and enable
   **Auth 2.0 Device Authorization Grant**.
   Reusing the SPA's client is deliberate: tokens then get exactly the
   audience (`diary-web`, the API's `DIARY_OIDC_AUDIENCE`) and realm roles
   (`diary-user`) the API already accepts.
2. Nothing else. If you prefer a dedicated `diary-mcp` client instead, enable
   the same toggle on it **and** add an audience mapper so its tokens carry
   `diary-web` in `aud`, or the API will reject them.

Sign in once, from any terminal:

```bash
ai-diary-mcp login
```

It prints a verification URL and a user code, you approve in your browser, and
the token pair is cached (owner-read/write only) for silent renewal afterwards.
If the server ever needs a token mid-conversation and none is cached, it runs
the same flow and prints the code on **stderr** — which MCP clients surface in
their server logs.

## Configuration

Environment variables (defaults match the local dev stack):

| Variable | Default | Notes |
| --- | --- | --- |
| `DIARY_MCP_KEYCLOAK_URL` | `http://localhost:8082` | Keycloak base URL, no realm path |
| `DIARY_MCP_REALM` | `diary` | |
| `DIARY_MCP_CLIENT_ID` | `diary-web` | Public client used for the device flow |
| `DIARY_MCP_API_URL` | `http://localhost:8080` | The diary API's base URL |
| `DIARY_MCP_TOKEN_FILE` | `~/.config/ai-diary-mcp/token.json` | Cached token pair |

For production, point `DIARY_MCP_API_URL` at the public API and
`DIARY_MCP_KEYCLOAK_URL` at the public Keycloak. Note that the presigned URLs
the API returns use the API's configured public S3 endpoint, so the machine
running this server must be able to reach object storage directly.

## Build and run

```bash
dotnet build src/AiDiary.sln
dotnet test src/AiDiary.Mcp.Tests        # 45 offline unit tests

dotnet run --project src/AiDiary.Mcp -- login     # interactive sign-in
dotnet run --project src/AiDiary.Mcp              # MCP stdio server
```

MCP client configuration (stdio):

```json
{
  "mcpServers": {
    "ai-diary": {
      "command": "dotnet",
      "args": ["/path/to/AI-Diary/src/AiDiary.Mcp/bin/Debug/net10.0/ai-diary-mcp.dll"]
    }
  }
}
```

Or publish a self-contained binary (`ai-diary-mcp`) and use that as the
command. **stdout is the MCP protocol channel** — the server writes its logs
and sign-in prompts to stderr only, and no configuration may change that.

## Security notes

- The cached token is a bearer credential for the diary: the file is
  `0600`, lives under the user's profile, and is never logged. `login` output
  goes to the terminal, not into a log file.
- Nothing is ever written to stdout except protocol frames.
- Note bodies exist only in memory during a `read_note` call, matching the
  API's own logging prohibitions.
- A deleted Keycloak account stops working immediately: the API rejects
  revoked subjects, and the tools surface a re-login hint on 401/403.