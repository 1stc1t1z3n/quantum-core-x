# User Guide

> :warning: This setup is currently only designed for testing!

In this guide a _User_ refers to someone who wants to host/administrate QCX.

## Prerequisites

* A TMP4 compatible client (just google for "TMP4 Client")
* A Quantum Core X executable:
    * [Build it yourself](./developer.md)
    * [Github Releases](https://github.com/MeikelLP/quantum-core-x/releases) (stable) - available from 0.1 forward
    * Directly from
      the [build pipelines](https://nightly.link/MeikelLP/quantum-core-x/workflows/dotnet-pipeline/main) (unstable).

## Quickstart

1. execute the `Eternexus\--dump_proto--\dump_proto.exe` in the (TMP4) client's directory. This should create two files
   directly next to the `dump_proto.exe`:

    * `item_proto`
    * `mob_proto`

   Put these files into the data folder

2. Your folder should look like this now:
  
    ```txt
    appsettings.json
    QuantumCore.Single.exe
    data/
      item_proto
      mob_proto
    [...some other files]
    ```

### Setup client

> Note that the ports differ in the Single setup than in the docker setup

Replace the contents of the `serverinfo.py` from your client with this:

```py
SERVER_NAME			= "QuantumCoreX"
SERVER_IP			= "localhost"
CH1_NAME			= "CH1"
PORT_1				= 13001
PORT_AUTH			= 11002
PORT_MARK			= 13000

STATE_NONE = "..."

STATE_DICT = {
	0 : "....",
	1 : "NORM",
	2 : "BUSY",
	3 : "FULL"
}

SERVER01_CHANNEL_DICT = {
	1:{"key":11,"name":CH1_NAME,"ip":SERVER_IP,"tcp_port":PORT_1,"udp_port":PORT_1,"state":STATE_NONE,},
}

REGION_NAME_DICT = {
	0 : "",		
}

REGION_AUTH_SERVER_DICT = {
	0 : {
		1 : { "ip":SERVER_IP, "port":PORT_AUTH, },

	}		
}

REGION_DICT = {
	0 : {
		1 : { "name" :SERVER_NAME, "channel" : SERVER01_CHANNEL_DICT, },						
	},
}

MARKADDR_DICT = {
	10 : { "ip" : SERVER_IP, "tcp_port" : PORT_MARK, "mark" : "10.tga", "symbol_path" : "10", },
}
```

For more information see [Client](client.md)

### Startup

```sh
./QuantumCore.Single.exe
```

Once you see

```
Start listening for connections on 127.0.0.1:13001 (game) 
Start listening for connections on 127.0.0.1:11002 (auth) 
Start listening for connections... 
```

you can connect to the game & auth server. The migrations create a default account in every environment:

```txt
username: admin
password: admin
```

It only works in `Development`. Its password is public, so outside `Development` `QuantumCore.Single` and
`QuantumCore.Auth` (also the Docker image) replace it on every start by the hash of a random secret nobody knows:
`admin`/`admin` is refused with a wrong password. Only a row that still has the seeded hash is touched, so the
account, its character `Admin` and its items are kept, and a password you set yourself stays.

Its character `Admin` (PID 1) is seeded in the `Operator` group, i.e. a GM with a known password. Outside the
`Development` environment, `QuantumCore.Single` and `QuantumCore.Game` (also the Docker image) remove that grant on
every start, so the published executables run in `Production` without it: `admin` is then a normal player. Granting
`Operator` to PID 1 again (in `PermissionUsers`) does not last, it is removed at the next start.
`Development` (`DOTNET_ENVIRONMENT=Development`, or `--environment=Development` on the command line) keeps it;
`dotnet run`, Aspire and the E2E tests use it.

### First admin account in production

There is no registration in the server yet, so the first account is made in the database:

1. Make a bcrypt hash of your password (any bcrypt tool, e.g. `htpasswd -nBC 12 "" | cut -d: -f2`, which asks for
   the password without showing it; do not pass it on the command line, it ends up in the shell history and `ps`).
   Do not reuse `admin`.
2. Insert the account in the auth database (`accounts`): a new `Id` (GUID), `Username`, `Password` (the hash),
   `Email`, `Status` = `1`, `DeleteCode` (7 characters). `CreatedAt`/`UpdatedAt` have defaults.
   Alternatively set your hash as the `Password` of the `admin` account: it then stays as you set it.
3. Log in, create a character and note its PID (`players.Id`).
4. To make that character a GM, add a row with its PID (not 1) and the `Operator` group id
   (`45bff707-1836-42b7-956d-00b9b69e0ee0`) to `PermissionUsers` and restart (or run `/reload_perms` as a GM).

If you copy a development database to production, the `admin` account is locked at the first start there (and
PID 1 loses `Operator`): `admin`/`admin` stops working. To use it again, set your own bcrypt hash as its `Password`
(`UPDATE accounts SET Password = '<hash>' WHERE Username = 'admin'`); it is then kept on the next starts.

Note: the character `Admin` (PID 1, level 99, gold and items) stays in the database, without GM and without a
usable password; delete it with its items if you do not want it.

## Next steps

By default, the server will start fine but many configurations may be missing. Please add them to add additional
features / data: [Configurations](../Configuration/index.md)
