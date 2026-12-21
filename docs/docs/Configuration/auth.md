# Auth Settings

The [`Hosting`](common.md#hosting) settings also apply, among them `Hosting:MaxConnectionsPerIp` (connections per IP, counted by this server alone) and the login failure limits (`Hosting:MaxLoginFailuresPerIp` and the others, counted by the auth and the game servers together).

## Account service (calls from the game)

Section: `Auth`

The game asks the auth server whether a delete code is right: `POST /internal/delete-code/check` with `{"accountId", "code"}` in the body and the credential as `Authorization: Bearer <credential>`. The answer is `{"match": true|false}` and nothing else; a wrong code, an unknown account and too many attempts (5 wrong codes per account in 15 minutes) give the same `false`. The answer carries no account data.

|Key|Type|Default|Required|Examples|Notes|
|---|---|---|---|---|---|
|`Credential`|`string`||outside Development|a random value of 32 or more characters|The same value as in the game server. Compared in constant time. Without it, outside Development, the endpoint is not mapped and the start logs a warning|
|`CredentialFile`|`string`||`false`|`/run/secrets/qcx-auth-credential`|Path of a file that holds it; used instead of `Credential` when set|

This HTTP port is not for players: it listens on `localhost:5000` by default (the Docker image listens on `5000` inside its network; do not publish it). In Development, without a credential, the endpoint answers without one, but only to requests from this machine (loopback); any other address gets 401. The health endpoints (`/health`, `/alive`) exist only in Development and say `Healthy` or not, nothing more.
