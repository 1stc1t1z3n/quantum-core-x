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

## Sanctions (suspend, ban, mute)

The sanctions of accounts live in the auth database (`account_sanctions`, never deleted: lifting one fills who and when).
The game server never opens that database: it asks the auth server over HTTP, with the same `Credential` as the delete code
check (`/internal/sanctions/...`). In the single process it is the same service, called directly.

- **Login:** a suspension or ban in force answers with the blocked-account code, after the password was right; the reason is never sent.
- **Door of the game:** `TokenLogin` asks again, so a token issued before the sanction, the one of a warp between cores and a login that raced the sanction do not enter. If the auth server does not answer, the entry is refused (the token is kept for a new try).
- **Open sessions:** the sanction is written first and only then is the account dropped on every core. A core that lost the message checks its sessions every 5 minutes (one call, outside the tick). If the auth server does not answer, the sessions stay as they are and the next pass tries again.
- **Mute:** holds for the chat line, the shout and the whisper. If the auth server does not answer, the last mute known stays (none if there was never one) and the next read waits 10 seconds.
- **Who may sanction whom:** the permissions are in the game's database, so the rule (not your own account, nor one with the same permissions or more than yours) is in the game's `RankedSanctions`, which the commands use. Rank: Operator 2, any other group 1, none 0. The auth server trusts the game's credential and does not repeat it.

## GM command log

`gm_command_log` is in the game database, written outside the tick by a queue of its own (a failing database logs a warning and the game goes on). Commands every player may use are not recorded. `GmCommandLog:RetentionDays` (default `0`, keep everything) removes older lines once a day when set.
