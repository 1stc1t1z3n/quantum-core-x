# Validation against Ulthar SF v2 (19 Dec 2026)

Comparison of our server with the original Ulthar SF v2 server and client, done by the
`protocol-engineer` and the `gameplay-engineer`. The original sources stay **outside the repo**
(`quantum-core-x-recursos`, rule 9 of CLAUDE.md): here only the behavior is described, without code.

Active defines in Ulthar v2 that change packets: sash (5 equipment parts), mob info
(Level and AIFlag), target HP with decimals, cheque, improved packet encryption. `FULL_YANG`
is off (yang in 4 bytes).

## Packets

Matches the original: SyncPosition, AffectAdd/Remove, all the `Party*` (layout), Pvp, ItemDestroy,
FlyTargeting/AddFlyTargeting, Shoot, TargetInfoLoad/TargetChange, CharacterUpdate, CharacterInfo,
SpawnCharacter, SetTarget, TokenLogin, Version, Handshake, Phase, GuildInvite, GuildInviteResponse.

| Packet | Difference | Severity | State |
|---|---|---|---|
| PartyInvite GC / PartyInviteAnswer CG | They carry the leader's **VID**; we sent the PID, and the real client discarded the invite | wrong data | fixed (`35ef2225`) |
| Attack CG 0x02 | Original: 8 bytes (type, victim VID, 2 of CRC). Ours reads 48 (`da9eb47a` says it matches the Ulthar v2 client) | desyncs if the binary is the original | **confirm with a capture of the real client (S0-02)** |
| AttackBroadcast GC 0xDC | Does not exist in the original client: an unknown header closes the client | closes the client if the binary is the original | **confirm with a capture (S0-02)**; only works on a modified client |
| HackCheck 0x69 | 256-byte buffer in the original; ours declares 255 | desyncs | confirm with a capture and fix |
| ShopItem (in ShopOpen) | Price is 4 bytes in the original (and in upstream); the fork made it 8 (`e4fb60b4`). Each item becomes 51 bytes instead of 47 | wrong data in the shop | confirm with a capture and go back to 4 bytes |
| SyncPosition | Layout OK. Since S2-08, the position is checked as in the original and resent (GC 0x05) to those nearby, with the GC Ownership (0x3E). Tighter than the original: only the victim of a hit by the owner less than 1 s ago is accepted, once per hit, and a player only while the owner can attack them (without this a client dragged anyone, review of #173) | — | done (S2-08) |

Expected sizes for the byte tests (with header): PartyInvite 5, PartyInviteRequest 5,
PartyInviteAnswer 6, PartyLeave 5, PartyAdd 30, PartyUpdate 21, PartyRemove 5, PartyLink/Unlink 9,
PartyParameter 2, Pvp 10, ItemDestroy 4, FlyTargeting 13, HackCheck 257, Shoot 2, TargetInfoLoad 5,
AffectAdd 22, AffectRemove 6, CharacterUpdate 41, CharacterInfo 56, SpawnCharacter 43, SetTarget 14,
ShopItem 47 (ShopOpen with 40 items: 1888), TokenLogin 52, Version 67, Handshake 13, Phase 2,
GuildInvite 6, GuildInviteResponse 7. The client's packets carry 1 more byte of sequence.

Ids: PartyInviteRequest, PartyInvite and PartyInviteAnswer use VID; PartyLeave, PartyAdd,
PartyUpdate and PartyRemove use PID; PartyLink/Unlink carry both. GuildInvite uses VID.

Encryption (checked in S0-04): our server encrypts nothing. There is no 0xFB/0xFA key exchange, and the XTEA keys the client sends in `LoginRequest` and `TokenLogin` are read and ignored; the sequence byte of the CG packets is read and discarded without validation. A client with `_IMPROVED_PACKET_ENCRYPTION_` active expects the key exchange and should not be able to talk to our server (confirm in the S0-02 capture); for the Ulthar v2 client to work, either the client is compiled without encryption or the server has to implement it (to be decided).

## Game rules

**Skills (the most serious).** In the original, `k` is the skill power: k = Power[level] / 100, with
the locale's power table (level 1 = 0,05; M1 = 0,50; G1 = 0,82; P = 1,25). The formulas also use
`lv`, `iq`, `str`, `dex`, `con`, `atk`, `def`, `maxhp`, among others, with parentheses,
decimals and functions (`floor`, `min`, `max`, `sqrt`...); the result is truncated. SP is checked and
spent (higher cost from G), toggle skills turn off at no cost and some drain SP per
tick. Ours uses `k` = whole level, only evaluates integers without parentheses and does not spend SP.

| Skill | Original | Ours |
|---|---|---|
| Berserk at M1 | ATT_SPEED 25, MOV_SPEED 10, 105 s, SP 120, cooldown 68 s | 1000, 400, 1860 s, SP 0, 263 s |
| Sword Aura, level 50, STR 60, M1 | ATT_GRADE 155, 55 s, SP 200 | 0 (does not apply the buff, but applies the cooldown) |
| Hosin, IQ 60, M1 | RESIST_NORMAL 17, 160 s, SP 120 | 0 |

**Party.** Maximum 8. Only the leader invites; the invite is blocked between empires, with a level difference
above 30, in a dungeon, if the target already has a party or blocks invites. The pending invite
expires in 10 s. If the leader leaves, or if only 2 remain, the party is dissolved (there is no
leadership handover). On disconnect, the member stays in the party as offline (unlink). Ours has none of
these limits, promotes a new leader and does not handle the disconnect.

**Status points.** `/stat` and `/stat_val` only accept st/ht/dx/iq (already fixed), with a maximum of
**90** per stat over the base value, blocked during transformation. There is `/stat-` with
a reset counter. Ours has a maximum of 99, limits to 10 per command and has no `/stat-`.

**PvP.** Any player can use `/pvp`, but it is request and acceptance: the first creates the request and
warns the target, the target accepts with `/pvp` back and only then do they enter the fight. It expires after 10 min without
combat, and there is a revenge mode. Ours puts both in the fight at once, with no state on the server.

**Guild.** Invite by VID and blocked between empires (already fixed). It expires in 10 s and is also blocked
by a quest in progress, a recent leave penalty, war and a full guild. Ours does not expire
and the other conditions are left as TODO.
