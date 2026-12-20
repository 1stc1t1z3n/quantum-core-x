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
|`Hosting:MinClientVersion`|`string`|`null`|`false`|`1.2.0`|auth server: a client of ours sends its version before the login; one below this is refused with the login status `VERSION`, after a packet with the version it needs (GC 0xF2). `null`: no minimum. The original client sends no version: see `AllowLegacyClient`|
|`Hosting:AllowLegacyClient`|`bool`|`true`|`false`|`true`, `false`|auth server: the original client, which sends no version, can log in. `false`: it is refused with the status `VERSION` (it shows its text for an unknown status), and never gets the 0xF2 packet, which it does not know|

## Serilog

Section: `Serilog`

|Key|Type|Default|Required|Examples|Notes|
|---|---|---|---|---|---|
|`Serilog:*`|||||Refer to [Serilog](https://github.com/serilog/serilog-settings-configuration)|
