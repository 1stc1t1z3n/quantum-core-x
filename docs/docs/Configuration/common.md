# Common Settings

## Cache

Section: `Cache`

|Key|Type|Default|Required|Examples|Notes|
|---|---|---|---|---|---|
|`Host`|`string`|`127.0.0.1`|`false`|`localhost`||
|`Port`|`ushort`|`6379`|`false`|`6379`|default value 13001 (game) and 11002 (auth)|

## Database

Section: `Database`

|Key|Type|Default|Required|Examples|Notes|
|---|---|---|---|---|---|
|`Provider`|`DatabaseProvider`|`null`|`true`|`postgresql`, `mysql`, `sqlite`||
|`ConnectionString`|`string`|`null`|`true`|`Server=localhost;Database=metin2;Uid=metin2;Pwd=metin2;`|Refer to [ConnectionStrings](https://www.connectionstrings.com)|

## Hosting

Section: `Hosting`

|Key|Type|Default|Required|Examples|Notes|
|---|---|---|---|---|---|
|`Hosting:IpAddress`|`string`|`0.0.0.0`|`false`|`127.0.0.1`|only IP addresses no host names|
|`Hosting:Port`|`ushort`||`false`|`13001`|default value 13001 (game) and 11002 (auth)|
|`Hosting:MaxConnectionsPerIp`|`int`|`5`|`false`|`5`, `0`|connections open at once from one IP address (IPv6: one /64); one more is closed on accept. Counted by the game and the auth server apart. `0`: no limit (tests, load tests: every bot is on 127.0.0.1). Loopback has no exception|
|`Hosting:MaxQueuedSendBytes`|`int`|`1048576`|`false`|`1048576`|bytes that may wait for a client that does not read them, after its own TCP buffers are full; above it the connection is closed and the character saved. Entering a zone with 100 players and 200 monsters in view takes about 18.5 KB. At least `65536`|
|`Hosting:PongTimeout`|`TimeSpan`|`00:01:00`|`false`|`00:01:00`, `00:00:00`|game server, counted from the login in every phase: a connection that sends packets but answers no Ping (a Pong every 5 s) for this long is closed and the character saved. Raise it together with `Hosting:IdleTimeout` for slow loading screens. A stop of the whole process does not count; a stopped tick does. `0`: off|
|`Hosting:MinClientVersion`|`string`|`null`|`false`|`1.2.0`|auth server: a client of ours sends its version before the login; one below this is refused with the login status `VERSION`, after a packet with the version it needs (GC 0xF2). `null`: no minimum. Major, minor and patch only: a revision (`1.2.0.5`) stops the start. The original client sends no version: see `AllowLegacyClient`|
|`Hosting:AllowLegacyClient`|`bool`|`true`|`false`|`true`, `false`|auth server: the original client, which sends no version, can log in. `false`: it is refused with the status `VERSION` (it shows its text for an unknown status), and never gets the 0xF2 packet, which it does not know|
|`Hosting:PacketLimits:Enabled`|`bool`|`true`|`false`|`false`|packet limits per connection (see below). `false`: none|
|`Hosting:PacketLimits:PerSecond`|`int`|`300`|`false`|`300`, `0`|packets a second of one connection; more are dropped. `0`: no limit|
|`Hosting:PacketLimits:CloseAtPerSecond`|`int`|`1000`|`false`|`1000`, `0`|packets a second of one connection, dropped ones included, above which it closes. `0`: never|
|`Hosting:PacketLimits:PerHeaderPerSecond`|`int`|`30`|`false`|`30`, `0`|packets a second of one header, for a header not in `Headers`; more are dropped. `0`: no limit|
|`Hosting:PacketLimits:Headers:<header>`|`int`|see below|`false`|`Headers:0x02 = 100`, `Headers:80 = 10`|limit a second of one header, in hex (`0x50`) or decimal (`80`); replaces the default of that header. `0`: no limit. A key that is not a byte stops the server at start|
|`Hosting:PacketLimits:DroppedToKick`|`int`|`50`|`false`|`50`, `0`|in game, dropped packets that close the connection (see below). `0`: dropped packets do not count|
|`Hosting:MaxLoginFailuresPerConnection`|`int`|`3`|`false`|`3`, `0`|wrong logins (wrong password, unknown account, a login while locked) on one auth connection before the auth closes it. The client opens a new connection for every attempt, so this stops bots only. `0`: no limit|
|`Hosting:MaxLoginFailuresPerIp`|`int`|`10`|`false`|`10`, `0`|wrong logins from one IP address (IPv6: one /64) before the auth answers `BLOCK` ("A tua conta está bloqueada.") to every login from it, the right password too, until `LoginLockout` passes without another. Counted in the shared cache by the auth and every game core together: wrong passwords, unknown accounts and refused `TokenLogin`s. Set the same value on the auth and the game servers. `0`: no limit|
|`Hosting:MaxLoginFailuresPerAccount`|`int`|`30`|`false`|`30`, `0`|wrong passwords for one account, from any IP, before the auth answers `BLOCK` to its logins until `LoginLockout` passes without another. Well above `MaxLoginFailuresPerIp`, so one IP alone cannot lock someone else's account (it takes at least three). While locked, an IP without failures still has its password checked: the owner gets in from a clean IP, and a wrong guess from it counts there, so that IP is refused from then on (without `MaxLoginFailuresPerIp` every IP is refused). The right password clears the count. `0`: no limit; cannot be negative|
|`Hosting:LoginLockout`|`TimeSpan`|`00:05:00`|`false`|`00:15:00`|a login lock ends this long after the last failure that counted (logins refused while locked do not count). Above `0`: the start fails otherwise, as with a negative `MaxLoginFailures*`|

### Packet limits

Every connection, auth and game, counts the packets it receives in a fixed window of one second, before any
handler:

- **Dropped:** a packet over `PerSecond`, or over the limit of its header, is read and thrown away; the handler
  never runs. Once a character is selected, each dropped packet also counts on the abuse counter of that player,
  the one of the refused moves and attacks: `DroppedToKick` drops close the connection (the counter forgets
  `DroppedToKick` / 50 drops a second: one a second by default). Before a character is selected, only the next
  limit applies.
- **Closed:** over `CloseAtPerSecond` packets in one second, dropped ones included, the connection closes at once.

The first drop of each second is logged (`Dropping packets of connection ...`), and so is each close (`over N
packets a second`, or `Closing the connection of <name>: packets over the limit too often`).

The defaults leave a wide margin over a player fighting and walking (measured by the E2E `PacketLimitTests`:
10 moves and 3 hits a second at most). Headers with their own default:

|Header|Packet|Limit a second|
|---|---|---|
|`0x02`|Attack (one per target hit)|100|
|`0x03`|Chat (it has a limit of its own too)|50|
|`0x07`|CharacterMove|100|
|`0x08`|SyncPosition (one per target pushed)|100|
|`0x0B`|ItemUse|60|
|`0x0D`|ItemMove|60|
|`0x0F`|ItemPickup|100|
|`0x33`|FlyTargeting|100|
|`0x35`|AddFlyTargeting (one per target)|100|
|`0x36`|Shoot|60|
|`0x04`, `0x05`, `0x06`, `0x0A`|CreateCharacter, DeleteCharacter, SelectCharacter, EnterGame|10|
|`0x50`|Guild (database work)|10|
|`0x6D`, `0x6F`|TokenLogin, LoginRequest|10|

Any other header: `PerHeaderPerSecond`. The window is fixed, so across the edge of two seconds up to twice a limit
can pass.

## Serilog

Section: `Serilog`

|Key|Type|Default|Required|Examples|Notes|
|---|---|---|---|---|---|
|`Serilog:*`|||||Refer to [Serilog](https://github.com/serilog/serilog-settings-configuration)|
