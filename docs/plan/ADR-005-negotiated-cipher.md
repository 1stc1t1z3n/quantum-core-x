# ADR-005 — Negotiated cipher: ECDH P-256, ECDSA and AES-GCM

Status: **proposed** (December 2026). Item S2-27; touches S2-12, S2-13, S2-14, S2-28 and S2-35. Continues
[ADR-002](ADR-002-protocol-encryption.md): the context (the original protocol does not protect data in transit, the
password and the token travel in clear) is there and is not repeated. This is option "D" of ADR-002 reduced to what matters: a
modern, authenticated cipher, **optional and negotiated**, for the clients that know it.

**Relation to ADR-002.** This ADR replaces recommendation 3 of ADR-002 (option B mandatory before the open beta) **on the
condition that the distributed client knows this cipher**; the beta condition becomes "cipher mandatory in production, by this
route or by option B". If we want to accept a client that does not know it, option B applies again. The three conditions of ADR-002
for changing the client remain valid and the decision belongs to the project owner.

## Decision

### 1. Negotiation

- The server **never starts** anything: a client that does not know the cipher receives and sends the same bytes as today. Whoever wants it asks for it
  right after the handshake (0xFF) and before login.
- Two fixed-size packets, with no `wSize` and no sequence byte:

  | Header | Direction | Name | Body | Total |
  |---|---|---|---|---|
  | `0xF6` | client → server | `CipherHello` | version (1), flags (1: bit 0 = the client requires the cipher, the others 0), ephemeral public key, uncompressed P-256 point (65) | 68 |
  | `0xF7` | server → client | `CipherAccept` | version (1), `fingerprint` (8), ephemeral public key (65), signature (64) | 139 |

  C++ to document in PR 1: `TPacketCGCipherHello { BYTE header; BYTE version; BYTE flags; BYTE pub[65]; }` and
  `TPacketGCCipherAccept { BYTE header; BYTE version; BYTE fingerprint[8]; BYTE pub[65]; BYTE sig[64]; }`.
- They are not in `OriginalClientPackets` and not registered. The server only sends `0xF7` in reply to a `0xF6`. **To be confirmed** against the
  S0-12 capture; if the original traffic uses them, another pair is chosen.
- **Option `Cipher = Off | Optional | Required`, per service (auth and game).** Default `Off` (`0xF6` is an unknown header). With
  `Optional` or `Required` **without a valid signing key startup fails** with a message that says which key is missing.
  - `Optional`: accepts `0xF6`; without it, speaks in clear.
  - `Required`: before the cipher is on, from the client only the handshake, the `0xF6` and the `StateCheck` (0xCE: it is accepted before
    login, carries no secrets and the reply goes out in clear) get through; any other packet closes the connection. From the server, before the `CipherAccept`,
    the handshake, the phase change that tells the client the handshake is over, the `Ping` and the reply to `StateCheck` go out: nothing with
    secrets. Changing from `Optional` to `Required` (or the other way round) requires **publishing the manifest with the new mode first** before changing the
    option, because the mode goes into the signature and the client takes it from the manifest; this is said in the option's documentation. The client **does not
    reply to `Ping` while the cipher is not on**: the reply would go in clear and `Required` would close the connection.
- **Who handles the `0xF6`:** the `PacketReader` hands it over like any packet and the `Connection` read loop handles it
  there, before reading more; so it goes through the packet limits (S2-35) and `IsClosed`. It is only valid **once, with the handshake
  finished and before any packet other than the handshake or the `StateCheck` arrives**; a second `0xF6`, one outside that window, or one with the cipher already on, closes the connection (it never
  renegotiates). The `Connection` gives the reader a `Stream` of its own (see point 4): `IPacketReader` does not change signature and does not
  need to know the phase, the option or the key.
- **After sending the `0xF6` the client never goes back to clear on the same connection** (the server already reads records). If the `0xF7` does not come,
  it aborts. In `Required` a client without the cipher closes.
- **`Optional` and the fallback:** the client that does not require the cipher remembers "this realm has used the cipher" (pinning, like HSTS) and starts to
  require it; the manifest can also say so. What remains unprotected: the **first** contact of a client that has never seen the
  realm encrypted and the manifest says nothing, where whoever cuts the `0xF6` makes the client speak in clear. It is the price of `Optional`;
  that is why production uses `Required`, with the flag in the manifest (S2-28).

### 2. Server authentication

An ECDH without a known key does not protect against an active attacker, so the server signs.

- **One ECDSA P-256 key per service** (auth and game, each with its own; a compromised machine only loses its own).
  `fingerprint` (the key's fingerprint) = first 8 bytes of the SHA-256 of the public key (SPKI).
- **Transcript**, concatenated in this order, with each variable-length field preceded by its size (u16 LE):
  `"QCX-CIPHER-1"`, service (1 byte: 1 = auth, 2 = game), realm identifier (UTF-8), server mode (1 byte: 1 =
  `Optional`, 2 = `Required`), the **68 bytes of the `0xF6` as they go on the wire, header included**, and the **75 bytes of the `0xF7` up to the
  signature (header, version, `fingerprint`, public key), header included**. `T = SHA-256(...)`.
- **Signature:** `ECDsa.SignHash(T, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)` (r ‖ s, 64 bytes); the client
  verifies with `VerifyHash` and the same format. The client **rebuilds T**: the service, the realm and the mode are those it expects
  for the address it connected to, they do not come from the wire; a `0xF7` from another service or realm does not verify.
- **Private key (PKCS#8):** outside the repo and the image, in a mounted file or secret, with permissions only for the
  service account; read once at startup, which confirms it is a valid ECDSA P-256 pair (a file with only the public key gives its own
  message). Never in logs (only the `fingerprint`). CI refuses private key text in the repository: a step of the existing
  workflow does a `git grep` for the PEM header of a private key, with an explicit exception for the test that writes it on purpose.
  The PR 2 implementation has **one `KeyFile` per service**; the configuration is `Hosting:Cipher` (base) with `Hosting:auth:Cipher` and
  `Hosting:game:Cipher` on top, and a section nobody reads, an unknown key or a `Mode` that is not one of the names
  (number included, or two names separated by a comma) fails startup.
- **Rotation:** the designed one has `current` (signs) and `next`: the server starts signing with `next` when the clients already
  know it (update window); the old one leaves the manifest afterwards. Until there is a manifest (S2-28) rotation is swapping the `KeyFile`,
  after the new public key is published. Compromised key: it leaves the manifest and the service changes key.
- **The client learns the keys from the signed manifest of S2-28** (a list of `fingerprint` + public key per service and realm, a flag
  "cipher mandatory"), signed by an offline root key that the client carries from the start. The manifest has a **version number
  that only goes up** (the client keeps the highest seen and refuses an older one) and a **short validity**, so that withdrawing a key also holds
  for those who have an old manifest still within its period. The format is in S2-28 ([ADR-006](ADR-006-signed-manifest.md)); until then the headless client's key list
  comes from the test configuration.
- **Realm memory (client):** a client that has already spoken with the cipher to a realm remembers it and **refuses a server of that realm
  that replies without it** (not even in `Optional`): without this, whoever gets in the middle strips the cipher from a client that knows how to use it. It is not in
  the headless client (see "To do").

### 3. Derivation, nonces, confirmation

- Raw ECDH secret (32 bytes, `DeriveRawSecretAgreement`) and HKDF-SHA256 with `salt = T`: `info = "qcx c2s"` and `"qcx s2c"`,
  36 bytes each = AES-256 key (32) + nonce prefix (4). One key per direction; the server's ephemeral key is **always new**
  per connection, never reused.
- **Nonce** of 12 bytes = prefix (4) ‖ u64 counter (8, **big-endian**), per direction, from 0, +1 per record, not sent. Each key serves at most
  2^32 records per direction: the connection **closes when the next record would be the 2^32nd** (the client logs in again).
  No renegotiation.
- **Key confirmation:** right after the `0xF7` the server sends an **empty record** (size 0, only the tag) and the client only
  sends the login after decrypting it. It proves that both derived the same keys. A record of size 0 is only valid
  as **the server's first record, once**; in any other case it closes the connection.
- **Any failure closes the connection, without recovering or distinguishing the cause:** invalid tag, `len` outside 1..4096 (0 only as above),
  counter at the limit, invalid point, invalid signature. No reply; one Warning per second for all connections, with no
  bytes, points, keys or exception text.
- **Received points:** validated before generating the ephemeral key: size, version, `0x04` prefix, coordinates < p and point on the
  curve (import through `ECParameters` + `Validate()`); P-256 has cofactor 1. An all-zero secret is refused.
- **Cleanup:** session keys and ECDH secret in zeroed arrays (`CryptographicOperations.ZeroMemory`) in a `finally`, also on
  failures of the cipher handshake; the ephemeral key is discarded right after the derivation; `AesGcm` (one per direction, with a 16-byte
  tag) and the private key are disposed on close. It is hygiene, not a defense against a dump with the process alive.

### 4. Framing

- After the `0xF7` the stream, in both directions, is only **records**: `len` (u16 LE, **1 to 4096**) ‖ ciphertext (`len`) ‖ tag (16);
  AAD = the 2 bytes of `len`. **18 bytes per record.** The maximum of 4096 holds in both directions (the headless client uses the same
  reader); a larger write is split into several records.
- The `Connection` gives the reader, and the writer, a `Stream` that wraps the socket's and is transparent until the cipher turns on. The
  `ReadBuffer` and `FillAsync` do not change: reading from the socket and decrypting stay in the wrapper, which has its own raw buffer (4096 + 18)
  and serves the decrypted bytes little by little, so the `ReadBuffer` does not need extra room and memory does not grow with the declared
  `len`. The raw buffer and the plaintext one are only rented when the cipher turns on and go back to the pool clean, also on a close in the middle; the
  `Dispose` waits for the read and write in progress to finish. The wrapper's `CanRead` follows the socket's. **In the client**, from
  the moment it asks for the cipher until it turns on, the wrapper hands over one byte per read: the server sends the `0xF7` and the empty record in the
  same write, and the `ReadBuffer` cannot read past the `0xF7` into a buffer that does not decrypt. With the cipher `Off` there is no
  wrapper: the path is today's, with no extra read, write, copy or allocation.
- **Sending:** one record per batched write; `WriteQueuedAsync` stays the only writer, so the counter needs no
  lock. The `CipherAccept` is the marker, **in a single queue element**: `SerializeQueued` stops at it, what comes before and the `0xF7` go out
  in clear **with the empty record in the same write**, the cipher turns on and the rest of the queue goes out encrypted (counter at 1). Nothing can sit between the `0xF7` and
  the cipher turning on. The keys are published (barrier) before the element enters the queue.
- **Bytes after the `0xF6`:** the client sends nothing before decrypting the empty record. The reader refuses a `0xF6` that is not the
  last in the read (bytes after it in the buffer): the connection closes. There is no cipher to "recover" from the packet buffer.
- **Cost per player** (18 B per record; the rates are estimates to be measured in E2E; the maximum is the 100 Hz tick, ADR-001):

  | | records/s | B/s |
  |---|---|---|
  | server → client, maximum (one per tick) | 100 | 1,800 |
  | server → client, typical (data in 25 of 100 ticks) | 25 | 450 |
  | client → server (up to 10 writes/s) | 10 | 180 |

  Typical ≈ 0.6 KB/s, maximum ≈ 2 KB/s per player (1000 players: 0.6 to 2 MB/s). The cipher handshake is 207 bytes once.

### 5. Cost of the cipher handshake

About 2.1 ms of CPU on the server (see Measurements), before any login. Rules, with **configurable** default values:
1. cheap rejection first (size, version, flags, prefix, point) and only then the ephemeral key; the bucket token is charged
   **in full before** importing the point and, if the request is invalid, everything is returned except the cheap part (a tenth): a request
   outside the budget is refused without spending the import, and valid simultaneous requests from a single address do not get stuck
   halfway through the charge (in two parts, each one took the cheap part and none the rest);
2. **cap on simultaneous cipher handshakes**: `max(2, cores / 4)`; those above the cap wait their turn up to the `LoginTimeout`
   (they delay, they do not refuse);
3. **rate per IP**: bucket of 100, refill of 20/s (an IP shared by many players, auth and game included, does not get
   blocked up to about 50 players; above that the client waits and retries); **global rate**: bucket of 2000, refill of
   500/s (about one core), with **25 % reserved** for addresses with a **recent complete login** (auth gave the token, or the
   game accepted the account; the memory has a cap of 10,000 addresses and a validity of 30 minutes, configurable), so that a spike of
   cipher handshakes from new addresses does not leave out those who have already played here. An address that used less than half of its
   bucket can take half of the reserve (all of it while there are no logins in memory, as after a restart); the others only take
   above it. In the worst case, with the global bucket exhausted by a spike, whoever arrives for the first time waits for the refill, which is 500 per second. When the global limit refuses there is a warning in the log, at most one per second. Above the rate the connection closes and the client retries with
   **increasing and random** wait;
4. **cheap refusals also count**, at a tenth of the cost of a complete cipher handshake.
- **Calculation for 1000 players entering after a restart:** that is 2000 cipher handshakes (auth and game), 2000 × 2.1 ms ≈ 4.2 s of CPU;
  they fit in the global bucket of 2000 and, with a cap of 5 cipher handshakes (20 threads / 4), they come out in about 0.85 s of wall clock. An IP with
  30 players entering at once spends 60 of its bucket of 100. Nobody is refused, not even those sharing the IP.
- A client that sends the `0xF6` and stops falls to the `LoginTimeout`.

### 6. Auth, game and the rest of the protocol

- **Negotiation is done on both connections**, each with its own keys and its own signing key. A warp or a change of
  core is a new connection with a new negotiation.
- **Sequence byte and `Pong`:** they do not change; integrity and order come from the record counter. The ADR-002 note about the
  `Pong` with a sequence comes from option B's protocol and does not apply.
- **S2-35:** counts packets after decryption, only once; the `0xF6` counts like the others. **Timeouts:** the negotiation fits in the
  `LoginTimeout`; `Idle` and `Pong` look at packets and stay as they are.

### 7. What becomes unnecessary

- **S2-13 and S2-12: postponed**, under the condition stated in "Relation to ADR-002" above. Option B has no server authentication or
  integrity, 80 bits, 14 algorithms and a new dependency. They come back if production has to accept a client that does not know this cipher.
- **S2-14** (internal TLS) continues, it is another connection. **S2-28** is a prerequisite of `Required` in production: it keeps the list of
  keys per realm, the "cipher mandatory" flag, the version that only goes up and the validity. **S2-35** goes on as it is.

### 8. .NET only

Only `System.Security.Cryptography`: `ECDiffieHellman`, `ECDsa`, `HKDF`, `AesGcm`, `SHA256`, `RandomNumberGenerator`. No
hand-made primitive or new dependency. Confirm `AesGcm.IsSupported` at startup. .NET 10 (the target of the external C# client,
S2-33) has the same APIs: to be confirmed in PR 1 with CI on `net11.0;net10.0`.

## Measurements

Local confirmation that `AesGcm`, `ECDiffieHellman`, `ECDsa` and `HKDF` work on Windows with .NET 11, and the cost of each.
Disposable console program (not in the repo), `dotnet run -c Release`, best of 5 runs of N repetitions after
warm-up, a single thread, with the rest of the PC in normal use (so orders of magnitude, not reference values).
Machine: AMD Ryzen AI 9 365, 20 threads, Windows 11 (10.0.26300), .NET 11.0.1 (SDK 11.0.101).

- Correctness: HKDF with vector 1 of RFC 5869 returns the expected result; both sides of the P-256 ECDH reach the same
  secret; AES-GCM decrypts what it encrypted and **refuses** a changed byte (`CryptographicException`).
- AES-256-GCM (32-byte key, 16-byte tag, 2-byte AAD):

  | Record | Encrypt | Decrypt |
  |---|---|---|
  | 64 B | 163 ns | 131 ns |
  | 512 B | 197 ns | 163 ns |
  | 4096 B | 434 ns | 462 ns |

- Cipher handshake: ECDH key generation 648 µs; secret derivation 725 µs; 64-byte HKDF 0.7 µs; ECDSA sign 127 µs,
  verify 106 µs. Full server side (import the client's key, generate the ephemeral, derive, HKDF, sign):
  **≈ 2.1 ms**; client side (generate, derive, HKDF, verify): ≈ 1.6 ms.
- Interpretation: at 100 records/s of 512 B, encrypting costs ≈ 20 µs of CPU per second per player (1000 players: ≈ 2 % of one core);
  the cipher handshake is the cost that shows, and only once per connection.

## Implementation plan

Three PRs, each with its own tests (rule 6).

1. **Primitives and packets** (S/M). Derivation, nonce, record (seal/open), point validation, key cleanup, `T` and the
   signature (P1363, `AesGcm` with a 16-byte tag), and the `0xF6`/`0xF7` packets with a byte test and the C++ struct.
   Tests: known vectors (HKDF RFC 5869; AES-GCM NIST SP 800-38D/Wycheproof; ECDH P-256 RFC 5903); exact bytes of `T` and of the
   record for fixed inputs; a `0xF7` from another service, realm or mode does not verify; invalid points (off the curve, infinity,
   prefix 0x00/0x02/0x03, X or Y >= p, zero secret) fail uniformly and without logging bytes; keys zeroed
   also on the error path.
2. **Keys, server and headless client, on auth and game** (M/L). Load the keys (`current`/`next`, valid pair, startup failure
   with a clear message, CI rule), `Cipher = Off | Optional | Required`, the `Stream` that wraps the socket, the
   `CipherAccept` in a single queue element, the cipher handshake limit (cap, rate per IP and global), and the client side.
   Tests: E2E with and without the cipher on the same server; `Required` refuses the client without the cipher, lets the `StateCheck` and the one with
   the cipher through; `Off` treats the `0xF6` as unknown; the bytes of a client without the cipher equal to today's; a duplicated `0xF6`, outside
   the window, with the cipher already on, truncated, trickled, with bytes after it, with an unknown version or flags; the client
   does not send login before the empty record and never goes back to clear; unknown key, invalid signature and missing `0xF7`
   abort before login; rotation (`next`); order in the queue (packets before the `0xF7` in clear, after it encrypted, with the tick
   sending during the negotiation); a changed, repeated, cut record and `len` 0 or 4097 close the connection; a flood of `0xF6`
   respects the limits; a client that sends the `0xF6` and stops falls to the `LoginTimeout`; closing in the middle of the cipher handshake and of a record
   without hanging tasks; logs of all failure cases without keys, points or content; `SendBenchmark` and `ReadBenchmark` with the
   cipher off within 5 %.
3. **Remaining wire cases and benchmark with the cipher on** (S). Two records in a single `read`, a record in 1-byte segments,
   `len` at the maximum and maximum + 1, cut tag, counter at limit - 1 and at the limit (a small injected limit), two connections
   without shared keys, S2-35 over the decrypted packets, the benchmark numbers with the cipher on.

The manifest part (key list, flag, version that only goes up, validity, refusal of an expired or older manifest) belongs to S2-28, defined in [ADR-006](ADR-006-signed-manifest.md).

## To do (part 3)

Done in part 3 (S2-27): the reserve of the global bucket for addresses with a recent login, the global limit warning, the counter
of addresses, the token charged before the point, the send buffer cleaned when it returns to the pool with the cipher on (`CipherStream.Sealing`;
off, `clearArray` is false and nothing is paid), the `Mode` with two names that fails startup, the benchmarks with the cipher on
(`Game.Benchmarks`, `CipherBenchmark`) and the E2Es of the per-address limit and of leaving and re-entering.

- On the client: realm memory. The key list already comes from the signed manifest (S2-28, ADR-006) in the headless client.
- Rotation with `next`: only after the manifest.

## Open

- The `0xF6`/`0xF7` headers against the S0-12 capture.
- Where the manifest's root key lives and how it is replaced (S2-28).
- The rates of records per player and the default values of the cipher handshake rate are estimates: measure in E2E and under load.
