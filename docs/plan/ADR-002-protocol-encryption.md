# ADR-002 — Protocol encryption and client adaptation

Status: **proposed** (19 Dec 2026)

## Context

Finding of S0-04 (PR #7): our server **encrypts nothing**.

- It does not do the key exchange of the Ulthar v2 `_IMPROVED_PACKET_ENCRYPTION_` (GC/CG 0xFB, GC 0xFA).
- The XTEA keys of `LoginRequest.EncryptKey` and `TokenLogin.Xteakeys` are read and ignored.
- The sequence byte of the CG packets is read and discarded without validation (`PacketReader`).
- Result: the password (in `LoginRequest`) and the login token (in `TokenLogin`) travel in clear.
  At rest the password is protected (BCrypt), but anyone on the path (public Wi-Fi, ISP,
  a compromised machine on the network) reads both.
- Before S1-13 the token only expired after 30 s **until its first use**: `TokenLoginHandler` removed its
  TTL (`PersistAsync`) and `PongHandler` renewed it, and whoever captured a clear `TokenLogin` opened
  another connection **while the victim was online**. **Since S1-13** the token is single-use: the
  `TokenLoginHandler` deletes it on accepting (`DelAsync`, only the one that deletes gets the session) and the end of the
  session, in any phase, deletes `account:token`. So as not to break the transitions between cores,
  `Warp` issues the same key again (30 s, single-use) **before** sending the packet
  (`SessionKeys.ReissueSessionKeyForWarpAsync`). Since S1-21 the token is also bound to the IP of the
  socket that logged in on auth (IPv4 mapped to IPv6 normalized; no proxy headers, which the client
  does not send), and `Warp` reissues it with the IP of the same connection: a `TokenLogin` from another IP is refused
  before the key is consumed. Whoever is behind the same NAT as the victim can still use
  a key captured within the 30 s of the login or of a warp; only option B closes that.
  Cases where the client's IP legitimately changes and the `TokenLogin` is refused (the player logs
  in again through auth):
  - **NAT hairpin between cores:** if auth or one core is reached by a public address and another
    core by the local network (the same router with and without hairpin), the server sees the public IP on one connection and the
    private one on the other. The cores and auth must all be advertised through the same path (`AdvertisedIpAddress`).
  - **CGNAT without "paired" pooling:** the operator may give a different public IP to each TCP connection of the
    same client (auth, game, warp). RFC 6888 recommends "paired" pooling (the same external IP for the
    same internal IP), but not all operators do it.
  - **Temporary IPv6 (RFC 8981) in long sessions:** the system changes the source address periodically;
    a warp after the change arrives from another IP. With the listener on IPv4 only (the case today) this does not happen.
  If these cases show up in production, the alternative is to compare only the prefix (/24 on IPv4, /64 on IPv6),
  which is decided with data on how many `TokenLogin` are refused because of the IP.
- The logs also expose secrets today, regardless of the cipher (rule 8): the `IN:`/`OUT:` debug logs
  (`PacketReader.cs`, around lines 94-100, and `Connection.cs`, around 172-177)
  serialize the whole packet as JSON, with the `LoginRequest` password and the tokens of `TokenLogin`
  and `LoginSuccess` (changing `ToString()` is not enough, these logs do not use it); and the Warning in
  `TokenLoginHandler.cs` (around line 64) records the account's **valid** token (`validSession`),
  active at the default level. Fixed in S1-13: packets with secrets implement
  `ISensitivePacket` and the `IN:`/`OUT:` logs only show the type; the unknown-header dump only shows the
  size; the `TokenLoginHandler` Warnings no longer carry keys.

What the Ulthar v2 client does (read in the extracted source outside the repo, `quantum-core-x-recursos`;
here it is only described, rule 9):

1. With the improved encryption compiled in, the client **does not use XTEA**: the old path (a fixed key
   in the client, XTEA keys generated at login) is turned off. The XTEA fields of the login stay
   for layout compatibility, but serve no purpose.
2. The one who starts the exchange is the **server**: after a valid handshake, the original server, instead
   of moving to the login/auth phase, sends a GC 0xFB packet with two 16-bit lengths and up to
   256 bytes of data (its public keys). The client generates its own, computes the secret and replies
   with a CG 0xFB of the same format (no sequence byte). The server sends GC 0xFA (4 bytes, in
   clear), turns the cipher on and only then changes phase; the client turns the cipher on when it receives 0xFA.
3. The exchange is a "unified" Diffie-Hellman (one static and one ephemeral pair on each side, both generated
   per connection) over the 1024-bit MODP group with a 160-bit subgroup of RFC 5114 (section 2.1):
   about 80 bits of security. **There is no server authentication**: nothing in the client pins the server's
   public key.
4. From the shared secret come the keys, the IVs and the choice of algorithm, one per direction, among 14
   entries (Twofish by default, RC6, MARS, Serpent, CAST-256, IDEA, two-key 3DES,
   Camellia, SEED, RC5, Blowfish, TEA, SHACAL-2), all in CTR mode, **with no MAC** (no integrity).
   The library in the client is Crypto++.
5. **If the server never sends 0xFB, the cipher never turns on** and the client speaks in clear. That is, from
   reading the source, the Ulthar v2 binary should work with our server as it is.
   This corrects the assumption of PR #7 ("the client expects the key exchange"): it still has to be confirmed with the
   real binary in S0-02.
   Note for S0-02: CG 0xFC (`TIME_SYNC`, which the original accepts in every phase after the
   handshake) is not registered in our server, so today a 0xFC is an unknown header and the
   connection closes. The capture should say whether the Ulthar v2 binary sends it; if so, it is registered with
   `[PacketPhase]` in all phases, like the handshake.
6. The sequence byte comes from a fixed 32,768-byte table embedded in the original client and server,
   and is turned on by the Python root (`net.SetPacketSequenceMode`). The original server closes
   the connection if the byte does not match the table's expected position.

At the same time, Hélder put on the table **changing the client to adapt to our server**,
which would also resolve the protocol divergences in dispute (`docs/qa/ulthar-v2-validation.md`):
Attack 8 vs 48 bytes, AttackBroadcast 0xDC, HackCheck 255/256, ShopItem price 4/8 bytes.

## Options

### A. Stay in clear (current state)

Do not start the exchange. By point 5, it does not require recompiling the client. (Compiling the client "without
encryption" would be worse: it would go back to XTEA with a known fixed key, which our server would also
have to implement for nothing.)

- Cost: zero.
- Risk: password and token readable by anyone on the path. Unacceptable on a server open
  to the internet; acceptable in development, LAN and E2E tests **only with test accounts** (on the LAN,
  shared Wi-Fi included, anyone on the same network reads the password).

### B. Implement on the server the key exchange and the cipher that the Ulthar v2 client expects

Packets 0xFB/0xFA, unified DH with the RFC 5114 group (`System.Numerics.BigInteger.ModPow`
is enough), derivation of keys/IV/algorithm as described above, a CTR cipher per direction on each connection.

- Cost: L. The hard part is the 14 algorithms: .NET only ships AES and 3DES; the rest needs a
  new dependency (BouncyCastle covers most; MARS and the details of some Crypto++ default parameters,
  such as the RC5 rounds and the TEA variant, are still to be confirmed). Each direction
  draws its own algorithm and the default entry is also Twofish: if an algorithm other than
  Twofish is missing, about 14 % of the connections fail (close to 1 in 7); if Twofish is missing, about
  27 %. That is, all 14 are needed.
- Layout per mode: with the cipher on, the client also starts sending the sequence byte in the Pong
  (0xFE), which today has no `Sequence`. The packet has to be read according to the cipher state, otherwise the
  connection loses sync.
- Tests: real exchange vectors captured against the original server in the VM (black box, without
  copying code) and a round trip with the headless client, which comes to implement the client side.
- Performance: CTR is cheap; with the batched sending of ADR-001 (step 3) it is one cipher per `WriteAsync`.
- Gain: protects the password and the token against someone who only listens, which is the realistic threat. Compatible
  with the Ulthar v2 binary without changing it.
- Limits: without server authentication, an active attacker on the path does man-in-the-middle; without
  MAC, encrypted traffic can be altered blindly; without a KDF, the keys and IVs come straight from the
  bytes of the shared secret, and the choice of algorithm depends on two of those bytes; 80 bits of
  security. It is strong obfuscation, not modern security.

### C. TLS or a tunnel in front of the server

The client does not speak TLS. It would only work with a component installed on the player's PC (local proxy,
launcher with a tunnel, VPN), which is one more binary to distribute and maintain, and which players
turn off or do not install.

- For the client: it does not work on its own; it only makes sense together with option D.
- For internal connections (auth ↔ game, MySQL, Valkey) it is the right option, and it does not depend on the client.

### D. Adapt the client to our server (client fork)

Maintain a fork of the Ulthar v2 client, compiled by us, that speaks our server's protocol:
a modern authenticated cipher (for example X25519 with the server's public key pinned in the client and
AES-GCM or ChaCha20-Poly1305) and the disputed packets aligned with the server.

What it requires:
- The client source is available outside the repo
  (`quantum-core-x-recursos/ulthar-sf-v2/extracted/client_src`). None of it enters the server repo
  (rule 9): the client fork lives in a separate private repository.
- Compiling: an old Visual Studio solution with external dependencies (Crypto++, embedded Python 2.7,
  etc.). Nobody has compiled it yet; it is the first risk to eliminate (S0-10).
- Distributing to players: an installer and a **patcher** with updates, file signing and
  a way to force the right version (the server refuses old versions in the Version packet).
- Maintaining: each fix in the client is a build, a patch and a manual test; the team of agents does not
  run the client in CI.

What we gain:
- Real security at login (an authenticated server, integrity), which B does not give.
- Less compatibility code on the server: the protocol can be simpler and identical on both
  sides, and the disputed divergences are decided by us.
- Freedom for features that today's client does not support (Phases 2 and 4 of the ROADMAP).

What we lose:
- Compatibility with the Ulthar and official clients that already exist: the player only gets in with
  our client.
- Time: a second product to maintain (client), with manual builds and visual regressions.
- Greater legal risk. The client, original or modified, is the property of Webzen and the source is leaked.
  Distributing the client is already the main risk in the ROADMAP (section 5); changing the binary from the
  leaked source adds that we start distributing a work derived from that source, and makes the
  separation "our engine is original, the client is the player's" harder. This is not legal
  advice: it is one more reason to talk to a lawyer before the open beta.

## Decision criterion

The **server adapts to the client by default** (rule 4: the client is the contract). Changing the client
is only worth it when all three conditions are met:

1. The gain cannot be had on the server alone (e.g. server authentication and integrity at login;
   a feature the client cannot show).
2. We already control distribution: the client compiles reproducibly, there is a patcher and there is a
   mandatory version (S0-10 done and approved).
3. Hélder accepted the added legal risk, after hearing it from someone who knows.

**General rule for the protocol divergences** (Attack, AttackBroadcast, HackCheck, ShopItem):
the reference is the **binary we distribute to players**. As long as there is no client fork,
that binary is the Ulthar v2 one as it is, and it is decided by the S0-02 traffic capture, never
by the source nor by what the fork "thinks". Each packet gets the S0-09 byte test, which pins the captured layout. If one day there is a client fork, the layout change goes into both sides in the
same patch, with the client version incremented.

## Recommendation

1. **Now (development): option A**, documented as insecure. The sequence byte stays
   unvalidated: validating it would require copying the client's table into the repo (rule 9) and would protect nothing against someone using the real client (bots and injectors send through the same path).
2. **Server mitigations that do not depend on the client** (now):
   - logs without password or token **at every level**: the debug `IN:`/`OUT:` omit or mask
     `LoginRequest`, `TokenLogin` and `LoginSuccess`, the `TokenLoginHandler` Warning stops
     recording the `validSession` and the `TokenLogin` `ToString()` stops including the `Key`
     (rule 8; done in S1-13);
   - a single-use token, invalidated on disconnect and reissued by `Warp` before the packet leaves
     (done in S1-13) and bound to the connection's IP (done in S1-21);
   - a limit on attempts per IP and per account, also counting invalid `TokenLogin` (today each
     one only closes the connection).
3. **Before the open beta: option B**, switchable by configuration and mandatory in production. *(The
   proposed [ADR-005](ADR-005-negotiated-cipher.md) replaces this requirement if the distributed client knows the
   new cipher; option B applies again if we want to accept a client that does not know it.)* It is the
   only one that protects the password without touching the client or increasing the legal risk. The new dependency
   (BouncyCastle or equivalent) is approved by this ADR if the spike confirms the 14 algorithms.
4. **Option C only on internal connections** (auth/game/DB/Valkey), when there is a deploy outside a
   private network.
5. **Option D stays under evaluation**, not decided: S0-10 organizes the client and says whether it compiles and how much
   it costs to maintain. If one day the client fork moves forward for other reasons (Phase 2/4
   features), the modern cipher goes into it and B becomes a compatibility mode.

Backlog items to create (the `producer` puts them in the BACKLOG with IDs):

| Title | Owner | Est. | Acceptance |
|---|---|---|---|
| Confirm in S0-02 that the Ulthar v2 binary gets into our server in clear, and capture the 0xFB/0xFA exchange against the original server in the VM (test vectors) | client-engineer | S | Capture saved outside the repo; a note in `docs/qa/` with the result |
| Login mitigations: token bound to the IP and to the session and invalidated on disconnect (transitions between cores keep working), rate limiting per IP and per account also counting invalid `TokenLogin`. The logs stay in S1-13 | security-engineer | S | Tests per rule: a token used from another IP is refused; transition between cores keeps working; no log with token or password at any level (Debug included) |
| Spike: the 14 algorithms in CTR in .NET (BouncyCastle or other) give the same bytes as Crypto++ | protocol-engineer | S | Test per algorithm with known vectors; list of what is missing |
| 0xFB/0xFA key exchange and per-connection cipher on the server and in the headless client, switched on by configuration (including the Pong with a sequence byte when the cipher is on) | protocol-engineer | L | Test with the VM vectors; E2E scenario of encrypted login; benchmark with no regression > 5 % |
| TLS on internal connections (auth/game, MySQL, Valkey) | devops-sre | S | Configuration documented and tested in Aspire |

## Consequences

- Until the option B item, none of our servers should accept players outside a trusted network (or, if ADR-005 is accepted, until there is a mandatory cipher by that route).
- On development servers, only test accounts: no tester uses a password they use
  anywhere else.
- The headless client has to speak both modes (clear and encrypted).
- The decision on the client fork is separate from this one: it depends on S0-10 and on the criterion above.
