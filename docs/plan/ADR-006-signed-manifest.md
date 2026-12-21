# ADR-006 — Signed manifest for updates and keys

Status: **proposed** (December 2026). Item S2-28. Continues [ADR-005](ADR-005-negotiated-cipher.md): the manifest is the source of the
public keys of each realm and of the required mode, and of a list of files for updates. We have no HTTP server of our own.

## Decision

### 1. Two files, served as static files

- `manifest.json`: UTF-8, JSON, up to 4 MiB. The signature is made over **the exact bytes of the file**; nobody rewrites or
  normalizes it before verifying.
- `manifest.json.sig`: 64 bytes, ECDSA P-256 (r ‖ s, IEEE P1363), in binary.
- The files in the list sit alongside, as static files behind HTTPS (nginx, Caddy or a CDN). HTTPS protects the
  transport; **trust comes from the signature**, so a CDN or a mirror does not need to be trusted.

### 2. Content

| Field | Meaning |
|---|---|
| `format` | 1. Any other value: the client refuses (it does not try to interpret) |
| `version` | integer >= 1 that **only goes up** |
| `issuedAt`, `expiresAt` | UTC. `expiresAt - issuedAt <= 14 days` (short validity) |
| `files[]` | `path` (relative, `/`), `sha256` (lowercase hex, 64), `size` (bytes) |
| `realms[]` | `id` (the same `Realm` as the server, 1..255), `cipherRequired`, `auth` and `game`, each with `address` (`host:port`) and `keys`: 1 or 2 entries, no repeats (the current one and the next one, for the ADR-005 rotation), each with `fingerprint` (hex of the 8 bytes from ADR-005) and `publicKey` (P-256 SPKI, base64). The client chooses the key by the `fingerprint` of the `CipherAccept` |
| `nextSigningKey` | optional: the public key (SPKI, base64) that will sign next |

All fields are mandatory (except the last): a missing `cipherRequired` does **not** mean `false`. Unknown fields,
repeated properties and names with different capitalization make the manifest refused. The `fingerprint` has to be that of the `publicKey`; the key
has to be P-256.

Only realms with the cipher in `Optional` (`cipherRequired: false`) or `Required` (`true`) go in the manifest; a realm in `Off` does not
go in. The auth and the game of the same realm use the same mode.

### 3. Signature and context

`digest = SHA-256("QCX-MANIFEST-1" ‖ 0x00 ‖ bytes of the file)`, `sig = ECDSA-SignHash(digest)`. The context is its own: the
cipher signature (ADR-005) is over a transcript that starts with `"QCX-CIPHER-1"`, so one does not serve as the other, even
if the key were the same. **It is not the same key**: the manifest signing key is an **offline** root key, distinct
from the signing keys of auth and game, which live on the servers.

### 4. What the client does

In this order, and any failure leaves the client with the **last good manifest** (or, if there is none, unable to enter):

1. Size above 4 MiB or empty: refuse.
2. **Signature** against the signing keys the client knows (the current one and the next one). Invalid: refuse, **without
   interpreting the content**.
3. Only then read the JSON and validate: `format`, maximum validity, `fingerprint`/keys, `realms` without repeated ids, paths and hashes.
4. **Expired** (`now >= expiresAt`): refuse. An `issuedAt` more than 10 minutes in the future: refuse.
5. **Older** than the highest `version` already seen: refuse. The same version is only accepted **with the same content**: the client keeps
   the version and the SHA-256 of the file when it starts using the manifest, and the same version with another hash is refused (the version does not
   serve to swap the content). A new manifest always carries a higher version.
6. A downloaded file is only kept if its size and SHA-256 are those of the manifest.

**A client without a valid manifest takes keys or mode from nowhere.** In particular, it does not fall back to `Optional` or to
"no cipher" because it cannot read the manifest. If it already has a good manifest still within validity, it uses it; if it has expired, it does not connect to
realms with a required cipher and tells the player they have to update. Withdrawing a compromised key works because the new manifest
has a higher version and the old one expires in at most 14 days.

### 5. Paths

Refused: a path that is a file and also the folder of another (`a` and `a/b`, case-insensitive), empty, absolute (`/x`, `\x`, `//server/x`), with `\`, with `..` or `.`, empty segments, drive letter or stream
(`:`), the characters `* ? " < > |` and control characters, names ending in a dot or space, reserved Windows names (`CON`, `PRN`,
`AUX`, `NUL`, `COM0-9`, `LPT0-9`, also with an extension), more than 240 characters (100 per segment) and **repeated entries, also
differing only in capitalization**. Resolution to disk also confirms that the path does not leave the folder.

### 5b. Implementation notes for the client

- Download without following symbolic links or redirects outside the server, and write first to a temporary file
  in the same folder, only renaming after the size and the hash check out.
- A **set-back clock** makes an expired manifest look valid: the client also keeps the most recent date it has seen and refuses a
  clock earlier than that, or confirms the time another way, before trusting the validity.
- Paths are compared byte by byte, without Unicode normalization: the file system may normalize (macOS), so the
  reader refuses paths that are not in NFC.
- The **next** signing key (`nextSigningKey` and the spare one) is also offline, like the current one; never on a server.

### 6. Signing key rotation

The client carries the current key from the start and, when it exists, the next one. The manifest signed by the current one can announce the next one in
`nextSigningKey`; the client, after verifying, adds it to those it knows. To rotate: (1) publish a manifest with the next
key in `nextSigningKey`; (2) wait for the clients to have it (the update window); (3) start signing with the next one
and announce a new "next"; (4) the old one leaves the known keys in a client version. Compromised signing
key: there is no remedy inside the manifest (whoever has it signs whatever they want); a new client is needed, which is why the root
key is offline, on a medium that is not connected to a server.

### 7. Implementation

- Library in `QuantumCore.Protocol` (`QuantumCore.Networking.Manifest`, targets `net11.0` and `net10.0`, no new dependencies):
  `ReleaseManifest`, `ManifestSigning` (`Sign`, `Verify`, `TryOpen`), `ManifestPath`. Usable by the server, the headless client and
  an external client.
- The `qc-manifest` tool (`src/Tools/QuantumCore.Manifest`): `keygen`, `create`, `sign`, `verify`. The private key is written
  only to a new file (never over an existing one, permissions for the owner only where the system allows it) and never goes to the log or to
  the output. CI refuses PEM headers of a private key in the repository: the tests generate the keys.
- The headless client receives the keys and the mode from a verified manifest (`CipherClientOptions.FromManifest`).
- Serving: see `docs/docs/Guides/release-manifest.md`.

## Alternatives

- **An HTTP server of our own**: no. A static folder is enough, and nginx/Caddy/CDN handle TLS, cache and load. It would only be justified
  by a delivery with per-player state, which is not the case.
- **JWS/JWT or CMS**: dependencies or parsing code over data not yet verified; here the signature is separate and the
  verification precedes the reading.
- **X.509 and certificate chains**: more surface than one or two keys known from the start.

## Open

- Where the client keeps the highest version seen and the good manifest (client side; the format does not depend on it).
- Partial/differential transfer of the files (not part of the format).
- The realm memory of ADR-005 can use the manifest: a realm that has been seen with `cipherRequired` does not regress.
