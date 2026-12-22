# ADR-007 - Server management API

Status: **proposed** (December 2026). Gives the backoffice and the website an internal door to read the state of the server and to ask
for a closed set of actions. It rests on [ADR-001](ADR-001-execution-model.md) (the world only changes on the tick),
[ADR-003](ADR-003-write-behind.md) and [ADR-004](ADR-004-session-and-saving.md) (write off the tick, "done" only after the commit) and
[ADR-006](ADR-006-signed-manifest.md) (ECDSA P-256 signature with its own label). Accounts and sanctions (S2-49, S2-50) already
exist; the item history (S2-48) comes in when it is in `main`.

## Decision

### 1. Where it lives and who gets in

- Each process exposes **its own part**, in the same format, under `/management/v1`: the auth process (accounts, sanctions,
  passwords) and the game process (status, characters, items, kick, notice). The web client joins the two addresses. In a single
  process (`Single`) both are on the same address.
- An internal HTTP server (Kestrel) started by the service itself, **off if `Management:Address` is not configured**. `http` only on
  `127.0.0.1`/`::1`; any other address needs `https` with a configured certificate, otherwise the service refuses to start. No Redis in
  between, no redirects, no CORS.
- **Three credentials**, one per scope: `Site`, `Read`, `Command` (`Management:Credentials:Site|Read|Command`, or `...File`), in the
  `ServiceCredential` pattern: 32 to 256 characters, compared in constant time, **two valid per scope** so they can be rotated without
  stopping (`Site`/`SiteNext`). The same value in two scopes refuses to start. A right credential on the wrong scope: 403. No credential
  or a wrong one: 401.
- Limits: maximum body (16 KiB for commands, 1 KiB elsewhere, 4 KiB for passwords), maximum response 1 MiB, requests per minute per
  credential scope (`Management:RequestsPerMinute:Site|Read|Command`; defaults 6000, 600 and 120), and a slow connection does not hold
  the service (header and body timeouts).
- A missing entity answers 404 **with a body and a stable code** (for example `{"error":"account-not-found"}`), so a client can tell
  it from a missing route (an empty 404).

### 2. Reads

Read from the database or from copies the tick publishes (an immutable snapshot swapped by reference); **never wait for the tick and
never touch the world**. Never returns a password hash, a character delete code, an IP, nor (outside the separate personal-data
request) the email. Search and paging are done on the server with a limited page size; text that looks like an email is refused.

### 3. Password check for the website

`POST /accounts/verify` (scope `Site`) uses **the same counters** as the login (`LoginFailures`, per account and per address, IPv6
by /64), with the address of the player that the Site sends (it is believed only because it comes with the Site credential). It
answers `ok`, `wrong` or `too-many-attempts`, the same for names that do not exist (they count too), and always computes the hash, on
at most a quarter of the cores at a time (above that, 429). The address must be one a player can have: the machine's own is refused.

### 4. Signed commands

`POST /commands` (credential `Command`), JSON body and signature in `X-Qcx-Signature` (ECDSA P-256, r || s, over SHA-256 of
`"QCX-COMMAND-1" || 0x00 || exact bytes of the body`). The public keys (at most two, for rotation) are in
`Management:Commands:PublicKeys`; with none the route does not exist. The server verifies **before reading**, refuses unknown or
repeated fields (400) and an invalid signature with 403 and no receipt. Then it decides again, without trusting the Admin: validity by
**its own** clock (at most 5 minutes in the future), realm, a closed list of types (`kick-character`, `send-notice`,
`sanction-account`, `lift-sanction`), the permission each type accepts (`character.kick`, `notice.send`, `account.mute`,
`account.suspend`, `account.ban`, `appeal.review`), the reason (up to 500), hourly limits **per author and per type**
(`Management:Commands:MaxPerHour`, 30) and a ceiling per type that does not depend on the author (`MaxPerHourPerType`, 200: the author
is text in the signed body), counted in the database after the command's row is stored, and it refuses to act on accounts with GM
permissions (those of a permission group: the `RankedSanctions` rule). Every signed command, refused or not, leaves a row in
`management_commands` (game database, 90 days).

- **Receipt and repeat.** The `id` is the key of the row. The same `id` with the same content (ignoring validity and the audit line)
  returns the stored receipt, also after a restart, because the decision reads from the database and not from memory. With other
  content it returns a "refused" receipt and the stored row stays as it was. A final state never changes
  (`UPDATE ... WHERE state = accepted`).
- **Receipt and effect do not fit one unit.** The receipt is in the game database and the sanction in the auth one. So the command's
  `id` goes to the sanction, in a unique column (`CommandId`, and `RevokeCommandId` for lifting), and
  `ISanctionService.ApplyAsync`/`LiftAsync` accept it and are idempotent: the same `id` returns the same sanction. This changes the
  plugin API (see `QUEBRAS-API.md`). The receipt is written **before** the effect ("accepted") and becomes "applied" **after** the
  effect is in the database; it does not go through the tick's write queue because none of the effects belongs to the world.
- **Refuse only what is certain.** An unexpected failure while running a command does not refuse it, because the effect may already be
  saved: it stays "accepted" and the recovery resolves it (a sanction by asking the auth server for the `id`, the rest once the command
  expired with the margin). An unknown account is an explicit refusal (`account-not-found`). A mute needs the permission its
  duration requires, decided by the server: up to 7 days `account.mute` (or a stronger one), without an end or longer `account.ban`.
- **Owner.** Each row keeps the `Owner` (realm and channel). Each instance only recovers its own; the others' only after
  `Management:Commands:RecoverOthersAfterMinutes` (10) without finishing.
- **Restart half way.** At startup (and every 10 seconds, if the auth server does not answer yet), a sanction or lift command left
  "accepted" **is resolved by asking the auth server for that `id`**: if the sanction exists it becomes "applied"; if it does not, it
  never happened and becomes "refused" **only after the command expired, with one minute of margin** (a call in flight may still
  write). It is never refused blindly. Calls that fail because the auth server does not answer are repeated (they are idempotent) and,
  when the attempts run out, stay "accepted" until this resolution. A **notice** leaves no effect in the database: if the server
  falls between showing it and storing the receipt, the receipt becomes "refused" (interrupted) even if the notice was shown. The same
  for kick.
- **Execution.** The HTTP handler records and puts the work in a **bounded queue** (`Management:Commands:QueueSize`, 256); when full,
  the command is refused with a receipt and the answer is 503. A single worker runs them in order. What touches the world (showing the
  notice) goes to the tick queue, which takes **at most `Management:Commands:MaxPerTick` per tick** (4). Network and database calls
  never run on the tick.
- **States.** requested (on the Admin side) -> accepted -> applied | refused. "unknown" is the 404 answer to `GET /commands/{id}` for
  an `id` never seen. The answer waits up to 5 s: 200 with the final receipt or 202 with `accepted`.
- **Kick on any core.** Resolves the character to the account in the game database; the shared key `account:token:{account}` says
  whether it is in the game; `account:drop-connection` (existing, from inside the cluster) is published, the core that has the session
  closes it and saves the character, and the receipt only becomes "applied" when the key disappears, which happens after saving. If
  the player changes core during the command, the key follows and the command waits for it wherever it is. If it does not leave in
  15 s, "refused".
- **Notice on all channels.** The core that received it shows it through the tick and publishes in the shared cache **only the exact
  body and signature**; each core repeats the full check (signature, permission, text, maximum validity, realm and channel) and ignores
  an `id` it already showed. Nothing from the cache is worth anything without the signature. The receipt of a notice for another
  channel says it was published and that nobody confirmed.
- **Sanction:** the auth server writes the sanction (with the `id`) and only then drops the session on every core. The reason of the
  request is internal; what the player reads comes in the command. Lifting first confirms the sanction belongs to that account.

### 5. Player account (credential `Site`)

Principle: whoever holds the site process must not be able to take over accounts. The Site credential alone can neither set a password,
nor confirm an email, nor close an account, nor read an email. **The auth server issues and checks the proof itself**; the rate limits
only slow things down. The routes (all under `/management/v1`, answers are `{"result": "..."}`; a missing account is a 404 with
`{"error":"account-not-found"}`):

| Route | Body | Results |
|---|---|---|
| `POST /accounts` | `userName`, `email`, `password`, `playerAddress`, `language` | `created`, `refused`, `name-taken`, `email-taken`, `too-many-attempts`, `email-unavailable` |
| `GET /accounts/mine/{id}` | | the owner's view: masked email, state, active sanctions (no characters, no raw email) |
| `POST /accounts/mine/{id}/email/send-code` | `language` | `sent`, `already-confirmed`, `too-many-attempts`, `email-unavailable` |
| `POST /accounts/mine/{id}/email/confirm` | `code` | `confirmed`, `invalid-code`, `too-many-attempts` |
| `PUT /accounts/mine/{id}/password` | `oldPassword`, `newPassword`, `playerAddress`, `language` | `changed`, `wrong-password`, `too-many-attempts`, `not-allowed` |
| `POST /accounts/forgot-password` | `identifier` (name or email), `playerAddress`, `language` | `accepted` (the same for any name; only the identifier is stored, the lookup and the mail happen after the answer), `too-many-attempts`, `email-unavailable`, `unavailable` |
| `POST /accounts/reset-password` | `identifier`, `code`, `newPassword`, `playerAddress`, `language` | `changed` (with `accountId`, so that the site closes that account's sessions on its side), `invalid-code`, `too-many-attempts`, `unavailable` |
| `POST /accounts/mine/{id}/deletion` | `password`, `playerAddress` | `scheduled` (with `dueUtc`), `wrong-password`, `too-many-attempts` |
| `POST /accounts/mine/{id}/deletion/cancel` | `password`, `playerAddress` | `cancelled`, `wrong-password`, `too-many-attempts` |
| `GET /accounts/mine/{id}/characters` (game) | | id, name, level, class, kingdom of each character: no items, no yang |

- **Proofs.** The old password is checked against the login's own failure counters (per account and per address), so the site is no
  shortcut to guess passwords. A forgotten password and an email confirmation use a **one-time code** the auth server creates and sends to
  the owner's email itself: 8 digits, stored only as a hash, valid 30 minutes (24 hours for the confirmation), used once, dead after 5
  wrong tries (counted per account and per address, so a stranger spends his own tries and cannot burn the owner's code). The recovery email names the account's user name. The answer to the site never says whether the account exists. Asking for or giving up a deletion needs the password. A
  deletion can be given up for as long as the deletion itself does not exist, also after the 30 days.
- **Accounts with GM permissions** (a character of the account has command permissions) are refused a password change through the site (`not-allowed`, only said after the old password was proved: before that a wrong password gets `wrong-password` as for anybody). For a forgotten password and a reset a staff account gets the same answers as everybody and no mail. In a single process the auth server asks the game's `IStaffAccounts` directly. With the two apart, the game server
  publishes the set of staff account ids in the shared cache (`staff:accounts`) at start and every `Management:StaffList:RefreshSeconds`
  (30), with an expiry of three times that, and the auth server reads it. **A permission given in the database reaches the auth server
  within one refresh (30 s by default): a new staff account can be reached through the site for that long at most.** A missing or expired
  list (the game server is down) is never read as "nobody is staff": the routes answer `unavailable` (the same for every identifier) and the
  auth server logs a warning, so an operator sees the cause.
- **Email.** A small outbox in the auth database: a row is saved in the same unit as the change that asks for it, a background worker
  sends it, tries again with a growing delay, and **erases the content once sent** (recipient, subject, body: the code is in it). Behind one
  interface with two implementations, chosen by configuration: SMTP (`Email:Smtp:Host|Port|User|Password|PasswordFile|From`, with .NET's own
  `SmtpClient`, STARTTLS always on: no new dependency; it does not do OAuth or provider APIs, a sender for one replaces it when a provider is
  chosen) and a local folder (`Email:Folder`), for development and tests. Without either, the routes that need email answer
  `email-unavailable`. Every password change sends a notice to the owner. An address is used only if `MailAddress` parses it to exactly the same text (accounts made in the game may hold any text as their email): otherwise the row is given up. A row that gave up, or whose code expired, loses its content. Each row is saved right after it is sent, and any failure except cancellation is caught per row. Codes and addresses never go to logs. Texts are in PT-PT and EN,
  together in one file (`EmailTexts`); the language comes in the request.
- **Caps that do not depend on `playerAddress`** (the site declares it): 10 per hour per account and per purpose, and per hour for the whole
  credential (300 per purpose, 200 registrations), besides 5 registrations an hour per address; for a forgotten password the counter per address comes first, then at most 3 mails an hour per account, and the cap for the whole credential only raises a warning in the log instead of blocking everybody. The player's address is required on every account route, and at most 1000 recovery requests wait at a time. Using a code is limited per address and per code, never per account, so that a stranger cannot use up the owner's tries. The login's failure limits also apply.
- **Record.** What is done through the site (password changed or reset, email confirmed, deletion asked or given up) is kept in
  `account_events`, in the database: no address, no code.
- **Rules still provisional (owner of the project):** a new account is born unconfirmed and does not enter the game until it confirms
  (the site still identifies it); after 24 hours unconfirmed, the name and email are free again; asking for deletion closes the game at once
  and gives 30 days (asking again does not move it); bcrypt cost 12; every change, and asking for a deletion, drops the unused login token and open sessions. An unconfirmed account is freed only when it has no unused code that is still valid. The codes are hashed with SHA-256 without a server secret: the configuration has no secret that fits (the credentials belong to the site), so a keyed hash waits for one.
- **Two-factor login** lives in the site's database and stays there. It protects the site session, not the game login: someone who knows
  the password still logs in to the game without it, and this server does not see it. That is one more reason the proofs above are
  checked here and not in the site.
- The route that returned an account's email by name or email was removed: nothing needs it.

## Delivery in parts

1. **Reads and base:** internal server, credentials, limits per scope (the Site's much higher), `/status`, `/health`,
   `/characters/{id}`, `/accounts/{id}`, sanctions, `/players`, `/accounts/find-by-email`, `/gm-commands` (paged by instant and `id`),
   `/accounts/verify`.
2. **Commands:** signature, receipts, queue, the four types, limits.
3. **Player account** (this one, on top of 2): register, email, password, forgotten password, delete, characters of an account.
4. **Later:** accesses, personal data, rankings, item movements (S2-48).

## Alternatives

- **Redis as the channel:** no; whoever got there would command the game.
- **A separate management service with database access:** it would duplicate the rules and change the database without going through
  the tick and the queue.
- **gRPC:** one more dependency and one more format; the web client already speaks JSON over HTTP.
- **No signature (credential only):** a stolen credential would command the game; the signing key lives only in the Admin.

## Open

- Does an account waiting to be deleted enter the game during the 30 days? What is kept of a sanctioned account that is deleted?
- Does an account with an unconfirmed email enter the game?
