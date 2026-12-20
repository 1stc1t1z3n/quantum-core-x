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
|`Hosting:MinClientVersion`|`string`|`null`|`false`|`1.2.0`|auth server: a client of ours sends its version before the login; one below this is refused with the login status `VERSION`, after a packet with the version it needs (GC 0xF2). `null`: no minimum. Major, minor and patch only: a revision (`1.2.0.5`) stops the start. The original client sends no version: see `AllowLegacyClient`|
|`Hosting:AllowLegacyClient`|`bool`|`true`|`false`|`true`, `false`|auth server: the original client, which sends no version, can log in. `false`: it is refused with the status `VERSION` (it shows its text for an unknown status), and never gets the 0xF2 packet, which it does not know|
|`Hosting:MaxLoginFailuresPerConnection`|`int`|`3`|`false`|`3`, `0`|wrong logins (wrong password, unknown account, a login while locked) on one auth connection before the auth closes it. The client opens a new connection for every attempt, so this stops bots only. `0`: no limit|
|`Hosting:MaxLoginFailuresPerIp`|`int`|`10`|`false`|`10`, `0`|wrong logins from one IP address (IPv6: one /64) before the auth answers `BLOCK` ("A tua conta está bloqueada.") to every login from it, the right password too, until `LoginLockout` passes without another. Counted in the shared cache by the auth and every game core together: wrong passwords, unknown accounts and refused `TokenLogin`s. Set the same value on the auth and the game servers. `0`: no limit|
|`Hosting:MaxLoginFailuresPerAccount`|`int`|`30`|`false`|`30`, `0`|wrong passwords for one account, from any IP, before the auth answers `BLOCK` to its logins until `LoginLockout` passes without another. Well above `MaxLoginFailuresPerIp`, so one IP alone cannot lock someone else's account (it takes at least three). While locked, an IP without failures still has its password checked: the owner gets in from a clean IP, and a wrong guess from it counts there, so that IP is refused from then on (without `MaxLoginFailuresPerIp` every IP is refused). The right password clears the count. `0`: no limit; cannot be negative|
|`Hosting:LoginLockout`|`TimeSpan`|`00:05:00`|`false`|`00:15:00`|a login lock ends this long after the last failure that counted (logins refused while locked do not count). Above `0`: the start fails otherwise, as with a negative `MaxLoginFailures*`|

## Serilog

Section: `Serilog`

|Key|Type|Default|Required|Examples|Notes|
|---|---|---|---|---|---|
|`Serilog:*`|||||Refer to [Serilog](https://github.com/serilog/serilog-settings-configuration)|
