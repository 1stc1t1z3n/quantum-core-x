# Signed release manifest

The manifest lists the files of a release and, for each realm, the address, the public signing keys and whether the cipher is
required (see ADR-006 and ADR-005). It is signed with an offline root key; clients trust the signature, not the download channel.

## Files

* `manifest.json`: the manifest, UTF-8 JSON.
* `manifest.json.sig`: the signature, 64 raw bytes, over the exact bytes of `manifest.json`.

The signature has its own context (`QCX-MANIFEST-1`), so it can never be mistaken for the cipher's. Use a key for the manifest
that is **not** one of the servers' cipher keys.

## The tool

```bash
cd src
dotnet run --project Tools/QuantumCore.Manifest -- <command>
```

| Command | What it does |
|---|---|
| `keygen <private-file> <public-file>` | Makes a P-256 key pair. Refuses to overwrite. Prints only the fingerprint |
| `create <folder> --version N --valid-days D --out manifest.json [--realms realms.json] [--next-key public-file]` | Lists the files of `<folder>` (SHA-256, size) |
| `sign <manifest> --key <private-file> [--out file]` | Writes the signature (default `<manifest>.sig`) |
| `verify <manifest> --key <public-file> [--key ...] [--sig file] [--folder dir] [--last-seen N]` | Checks signature, content and, with `--folder`, every file |

`realms.json` is a list of realms:

```json
[{ "id": "pt-main", "cipherRequired": true,
   "auth": { "address": "auth.example.org:11002", "fingerprint": "<16 hex>", "publicKey": "<SPKI base64>" },
   "game": { "address": "game.example.org:13001", "fingerprint": "<16 hex>", "publicKey": "<SPKI base64>" } }]
```

The private key never goes in the repository or in a log. Keep it offline, with access for the people who publish only. Choose
`--valid-days` of 14 or less and publish a new manifest (same or higher `--version`) before the old one expires.

## Serving

Put the folder (the files, `manifest.json` and `manifest.json.sig`) behind HTTPS as static files. There is no server of our own.

nginx:

```nginx
server {
    listen 443 ssl;
    server_name updates.example.org;
    root /srv/release;
    location = /manifest.json     { add_header Cache-Control "no-cache"; }
    location = /manifest.json.sig { add_header Cache-Control "no-cache"; }
    location /                    { add_header Cache-Control "public, max-age=3600"; autoindex off; }
}
```

Caddy:

```caddyfile
updates.example.org {
    root * /srv/release
    file_server
    @manifest path /manifest.json /manifest.json.sig
    header @manifest Cache-Control "no-cache"
}
```

A CDN works the same way: do not cache the two manifest files for long (the validity is short), and upload the signature with the
manifest. Publish the data files first and the manifest last, so a manifest never lists a file that is not there yet.

## Reading it in code

```csharp
var error = ManifestSigning.TryOpen(manifestBytes, signatureBytes, trustedKeys, DateTimeOffset.UtcNow, lastSeenVersion, out var manifest);
if (error != ManifestError.None) { /* keep the last good manifest */ }
var cipher = CipherClientOptions.FromManifest(manifest!, "pt-main"); // headless client
```

`TryOpen` verifies the signature before reading the content and refuses: a signature that does not verify, an expired manifest,
a version older than `lastSeenVersion`, a validity above 14 days, repeated entries, and unsafe paths (absolute, `..`, drive
letters, reserved Windows names). After downloading a file, check it with `ManifestFile.Matches` before keeping it.

## Changing a realm from Optional to Required

Publish the manifest with `cipherRequired: true` first, then change the server's `Cipher:Mode` (see `common.md`).

## Rotating the signing key

Publish a manifest with `nextSigningKey` set; wait for clients to take it; sign with the next key and announce a new next one.
