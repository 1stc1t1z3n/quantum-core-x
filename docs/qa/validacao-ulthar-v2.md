# Validação contra o Ulthar SF v2 (19 dez. 2026)

Comparação do nosso servidor com o servidor e o client originais do Ulthar SF v2, feita pelo
`protocol-engineer` e pelo `gameplay-engineer`. Os sources originais ficam **fora do repo**
(`quantum-core-x-recursos`, regra 9 do CLAUDE.md): aqui só se descreve o comportamento, sem código.

Defines ativos no Ulthar v2 que mudam pacotes: sash (5 partes de equipamento), info de mobs
(Level e AIFlag), HP do alvo com decimais, cheque, encriptação melhorada de pacotes. `FULL_YANG`
está desligado (yang em 4 bytes).

## Pacotes

Bate com o original: SyncPosition, AffectAdd/Remove, todos os `Party*` (layout), Pvp, ItemDestroy,
FlyTargeting/AddFlyTargeting, Shoot, TargetInfoLoad/TargetChange, CharacterUpdate, CharacterInfo,
SpawnCharacter, SetTarget, TokenLogin, Version, Handshake, Phase, GuildInvite, GuildInviteResponse.

| Pacote | Diferença | Gravidade | Estado |
|---|---|---|---|
| PartyInvite GC / PartyInviteAnswer CG | Levam o **VID** do líder; enviávamos o PID, e o client real descartava o convite | dados errados | corrigido (`35ef2225`) |
| Attack CG 0x02 | Original: 8 bytes (tipo, VID da vítima, 2 de CRC). O nosso lê 48 (`da9eb47a` diz que bate com o client do Ulthar v2) | dessincroniza se o binário for o original | **confirmar com captura do client real (S0-02)** |
| AttackBroadcast GC 0xDC | Não existe no client original: um header desconhecido fecha o client | fecha o client se o binário for o original | **confirmar com captura (S0-02)**; só funciona num client modificado |
| HackCheck 0x69 | Buffer de 256 bytes no original; o nosso declara 255 | dessincroniza | confirmar com captura e corrigir |
| ShopItem (em ShopOpen) | Preço é 4 bytes no original (e no upstream); o fork passou-o a 8 (`e4fb60b4`). Cada item fica com 51 bytes em vez de 47 | dados errados na loja | confirmar com captura e voltar a 4 bytes |
| SyncPosition | Layout OK. Desde o S2-08, a posição é verificada como no original e reenviada (GC 0x05) a quem está perto, com o GC Ownership (0x3E). Mais apertado que o original: só se aceita a vítima de um golpe do dono há menos de 1 s, uma vez por golpe, e um jogador só enquanto o dono o pode atacar (sem isto um client arrastava qualquer um, revisão do #173) | — | feito (S2-08) |

Tamanhos esperados para os testes de bytes (com header): PartyInvite 5, PartyInviteRequest 5,
PartyInviteAnswer 6, PartyLeave 5, PartyAdd 30, PartyUpdate 21, PartyRemove 5, PartyLink/Unlink 9,
PartyParameter 2, Pvp 10, ItemDestroy 4, FlyTargeting 13, HackCheck 257, Shoot 2, TargetInfoLoad 5,
AffectAdd 22, AffectRemove 6, CharacterUpdate 41, CharacterInfo 56, SpawnCharacter 43, SetTarget 14,
ShopItem 47 (ShopOpen com 40 itens: 1888), TokenLogin 52, Version 67, Handshake 13, Phase 2,
GuildInvite 6, GuildInviteResponse 7. Os pacotes do client trazem mais 1 byte de sequência.

Ids: PartyInviteRequest, PartyInvite e PartyInviteAnswer usam VID; PartyLeave, PartyAdd,
PartyUpdate e PartyRemove usam PID; PartyLink/Unlink levam os dois. GuildInvite usa VID.

Encriptação (verificado no S0-04): o nosso servidor não encripta nada. Não há troca de chaves 0xFB/0xFA, e as chaves XTEA que o client manda no `LoginRequest` e no `TokenLogin` são lidas e ignoradas; o byte de sequência dos pacotes CG é lido e descartado sem validação. Um client com `_IMPROVED_PACKET_ENCRYPTION_` ativo espera a troca de chaves e não deve conseguir falar com o nosso servidor (confirmar na captura do S0-02); para o client do Ulthar v2 funcionar, ou o client é compilado sem encriptação ou o servidor tem de a implementar (a decidir).

## Regras de jogo

**Skills (o mais grave).** No original, `k` é a potência da skill: k = Potência[nível] / 100, com
a tabela de potência do locale (nível 1 = 0,05; M1 = 0,50; G1 = 0,82; P = 1,25). As fórmulas usam
também `lv`, `iq`, `str`, `dex`, `con`, `atk`, `def`, `maxhp`, entre outras, com parênteses,
decimais e funções (`floor`, `min`, `max`, `sqrt`...); o resultado é truncado. O SP é verificado e
gasto (custo maior a partir de G), as skills toggle desligam-se sem custo e algumas drenam SP por
tick. O nosso usa `k` = nível inteiro, só avalia inteiros sem parênteses e não gasta SP.

| Skill | Original | O nosso |
|---|---|---|
| Berserk em M1 | ATT_SPEED 25, MOV_SPEED 10, 105 s, SP 120, cooldown 68 s | 1000, 400, 1860 s, SP 0, 263 s |
| Aura da Espada, nível 50, STR 60, M1 | ATT_GRADE 155, 55 s, SP 200 | 0 (não aplica o buff, mas aplica cooldown) |
| Hosin, IQ 60, M1 | RESIST_NORMAL 17, 160 s, SP 120 | 0 |

**Party.** Máximo 8. Só o líder convida; o convite é bloqueado entre impérios, com diferença de
nível acima de 30, em dungeon, se o alvo já tem party ou bloqueia convites. O convite pendente
expira em 10 s. Se o líder sai, ou se ficam só 2, a party é dissolvida (não há passagem de
liderança). Ao desligar, o membro fica na party como offline (unlink). O nosso não tem nenhum
destes limites, promove um novo líder e não trata o desligar.

**Pontos de estado.** `/stat` e `/stat_val` só aceitam st/ht/dx/iq (já corrigido), com máximo de
**90** por stat sobre o valor base, bloqueados durante a transformação. Existe `/stat-` com
contador de resets. O nosso tem máximo 99, limita a 10 por comando e não tem `/stat-`.

**PvP.** Qualquer jogador pode usar `/pvp`, mas é pedido e aceitação: o primeiro cria o pedido e
avisa o alvo, o alvo aceita com `/pvp` de volta e só então entram em luta. Expira após 10 min sem
combate, e há modo de vingança. O nosso põe os dois em luta logo, sem estado no servidor.

**Guilda.** Convite por VID e bloqueado entre impérios (já corrigido). Expira em 10 s e é bloqueado
também por quest em curso, penalização de saída recente, guerra e guilda cheia. O nosso não expira
e as outras condições estão como TODO.
