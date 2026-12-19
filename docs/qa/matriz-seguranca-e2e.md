# Matriz de cenários E2E de segurança (S0-08)

Dono: `qa-automation`. Estado do código verificado em 19 dez. 2026 (`main` em `2a8f4040`).

Cada cenário descreve um bot batoteiro (o que envia e o resultado esperado no servidor) e o
controlo com um bot normal, para não haver falsos positivos. Os cenários entram no `Tests/E2E`
(S0-05) à medida que o client headless (S0-04) os suportar. Este documento é só a especificação:
não há código nem testes.

Inspiração: os testes de integração `*Security` do open-mt2 (`test/integration/game`, GPL-3.0).
Daí vêm só as ideias dos cenários; nenhum código foi copiado. O nome do ficheiro do open-mt2 vem
indicado em cada cenário que nasceu dele.

## Como ler

- **Hoje: deve passar já.** O nosso código já tem a defesa; o cenário entra como teste de regressão.
- **Hoje: falha até X.** A defesa ainda não existe. O cenário entra como falha conhecida, marcada
  com o ID do item, e o dono desse item tira a marca no PR da correção (regra "um bug vira primeiro
  um cenário que falha"). Quando o item ainda não existe no BACKLOG, aparece como `P-A` a `P-H`
  (propostas no fim do documento, para o `producer` atribuir ID).
- **Ligação:** "mantida" quer dizer que o bot continua a jogar e os pacotes seguintes são
  processados; "fechada" quer dizer que o servidor fecha o socket e guarda o jogador uma vez.
- **Registo:** hoje não há contador de pacotes inválidos. Até haver métrica (proposta no S1-06), o
  cenário verifica o registo (`ILogger` capturado pelo host de teste), sem payload nem token.

Capacidades do bot que cada cenário pede (para o S0-04):

- **Normal:** a API de alto nível (`ConnectAsync`, `EnterGameAsync`, `MoveToAsync`, `AttackAsync`...).
- **Bruto:** enviar bytes arbitrários, vários pacotes num só write, um pacote partido em dois writes,
  fechar o socket a meio.
- **Multi:** duas ligações da mesma conta ou do mesmo token.
- **Estado:** asserções no estado do servidor pelo `IServiceProvider` do host (`IWorld`, repositórios,
  BD), e não só nos pacotes que o bot recebe.

## Notas para quem implementa os cenários

1. **A primeira personagem da BD é operador.** A seed `PermUser` dá o grupo `Operator` ao `PlayerId = 1`.
   Numa BD SQLite nova, o primeiro bot a criar personagem fica GM. O bot "normal" não pode ser o PID 1:
   cria-se primeiro uma personagem de controlo GM (útil para dar itens e ouro) e só depois os outros.
2. **Cache em memória.** No `Single`, `InMemoryRedisStore.PersistAsync` não faz nada (o TTL da chave
   mantém-se) e o pub/sub funciona dentro do processo. Os cenários de token (SEC-12, SEC-13) têm de
   respeitar estes tempos; o caso "token persistido sem TTL" só se reproduz contra Valkey/Redis.
3. **Os handlers correm na thread da ligação** até ao S1-01. Esperar sempre por uma condição ou por um
   pacote com timeout; nunca `Thread.Sleep`.
4. **Dano:** hoje o servidor envia linhas de debug de dano por chat ao atacante e à vítima
   (`SendDebugDamage`). Os cenários de combate verificam o `DamageInfo` e o HP no servidor, não essas
   linhas, que podem desaparecer no S2-04.
5. Coordenadas, distâncias e limites concretos (alcance, cadência, janela de chat) ficam fixados pelo
   dono de cada item; os valores abaixo são os do comportamento original, para orientação.

---

## Rede e framing (`src/Core`, `src/Core.Networking`)

### SEC-01 · Pacotes juntos e partidos
- **Bot batoteiro:** dois pacotes válidos (dois `ItemMove`) num só write; um `ChatIncoming` partido
  em dois writes com 50 ms de intervalo; o byte de sequência no fim de cada pacote CG.
- **Esperado:** os três pacotes processados por ordem; ligação mantida.
- **Bot normal:** o mesmo fluxo pela API normal.
- **Defesa:** S1-06 (não regredir). **Hoje: deve passar já.** O `PacketReader` lê campo a campo com
  `ReadExactlyAsync`, por isso não depende das fronteiras do TCP.
- **Bot:** bruto. open-mt2: `packetFraming`.

### SEC-02 · Pacote implementado sem efeito no meio do tráfego
- **Bot batoteiro:** `SyncPosition` (que o client real envia ao limpar a lista de vítimas) seguido de
  um `ItemMove` no mesmo write; depois o mesmo `SyncPosition` partido em dois writes.
- **Esperado:** o `SyncPosition` é lido e ignorado; o `ItemMove` que vem atrás é executado; ligação mantida.
- **Bot normal:** combate normal com `SyncPosition` periódicos não perde movimentos nem ataques.
- **Defesa:** S1-06. **Hoje: deve passar já.** `SyncPositionHandler`, `ShootHandler`,
  `FlyTargetingHandler` e `CharacterPositionHandler` existem e não fazem nada; um pacote definido sem
  handler só dá um aviso em `ServerBase.CallListenerAsync` e a leitura continua.
- **Bot:** bruto. open-mt2: `unimplementedHeaderResyncSecurity`.

### SEC-03 · Header desconhecido
- **Bot batoteiro:** depois de entrar no jogo, um byte de header que não existe em nenhum protocolo
  (ex.: `0xEE`) seguido de um `ItemMove`, no mesmo write; 1 s depois, outro `ItemMove`.
- **Esperado:** header registado (conta, header, sem payload em produção) e contado; os bytes que
  vinham no mesmo read perdem-se (sem tamanho não há como resincronizar); a ligação é mantida e o
  segundo `ItemMove` é executado. Acima de N headers desconhecidos por minuto, a ligação fecha.
- **Bot normal:** nunca envia headers desconhecidos; zero registos.
- **Defesa:** S1-06. **Hoje: falha até S1-06.** `PacketReader` lança `NotImplementedException` e
  `Connection.ExecuteAsync` fecha a ligação. Em Development ainda fica 1 s a ler o resto do stream.
- **Bot:** bruto. open-mt2: `packetFraming` (caso do header desconhecido).

### SEC-04 · Pacote do protocolo original que ainda não implementamos
- **Bot batoteiro:** um pacote CG que o client original envia, com o tamanho do original, mas que não
  está definido em `CorePluginAPI/Packets` (a lista sai da captura do S0-02), seguido de um `ItemMove`.
- **Esperado:** o servidor salta exatamente o tamanho conhecido, regista em debug (é tráfego legítimo,
  não um aviso) e executa o `ItemMove`; ligação mantida.
- **Bot normal:** usa a UI de funcionalidades que ainda não temos (ex.: troca) e não é desligado.
- **Defesa:** S1-06 (precisa da tabela de tamanhos do original). **Hoje: falha até S1-06.** É tratado
  como header desconhecido e a ligação fecha.
- **Bot:** bruto. open-mt2: `unimplementedHeaderResyncSecurity`.

### SEC-05 · Tamanho dinâmico acima do buffer ou abaixo do mínimo
- **Bot batoteiro:** `ChatIncoming` com o campo `Size` a 60 000 (acima do `BufferSize` de 4096); noutra
  ligação, `Size` a 0 (menor do que a parte fixa do pacote).
- **Esperado:** ligação fechada e registada; o servidor continua a aceitar ligações e os outros bots
  não notam nada.
- **Bot normal:** mensagens de chat de 1 a 512 caracteres passam.
- **Defesa:** S1-06. **Hoje: deve passar já.** O `AsMemory(0, size)` dá `ArgumentOutOfRangeException`,
  o `PacketReader` relança como `InvalidOperationException` e a ligação fecha. O S1-06 deve trocar
  isto por uma verificação explícita, sem mudar o resultado.
- **Bot:** bruto. open-mt2: `packetFraming` (tamanho absurdo).

### SEC-06 · Pacote incompleto pendurado e ligação muda
- **Bot batoteiro:** `ChatIncoming` a anunciar 4000 bytes e envia só 10; depois não envia mais nada
  nem responde aos `Ping`. Variante: 200 ligações abertas que ficam paradas no handshake.
- **Esperado:** ligação fechada depois de um timeout de leitura (ex.: 30 s) ou de falhar os `Pong`;
  as ligações paradas não seguram recursos para sempre.
- **Bot normal:** parado na cidade 10 min, a responder aos `Ping`, continua ligado.
- **Defesa:** S1-06 (acrescentar ao critério: timeout de leitura e de `Pong`). **Hoje: falha até S1-06.**
  `ReadExactlyAsync` espera sem prazo; o `PongHandler` só renova TTLs na cache e nada fecha uma
  ligação que deixou de responder.
- **Bot:** bruto.

### SEC-07 · Exceção dentro de um handler
- **Bot batoteiro:** `SelectCharacter` de um slot vazio (o handler lança `InvalidOperationException`);
  em jogo, `Attack` com o VID de um item no chão (`GroundItem.GetPoint` lança `NotImplementedException`).
- **Esperado:** exceção registada; o pedido é ignorado; ligação mantida e estado inalterado.
- **Bot normal:** seleciona um slot com personagem e entra.
- **Defesa:** S1-06. **Hoje: falha até S1-06.** `ServerBase.CallListenerAsync` apanha a exceção e
  chama `connection.Close()`.
- **Bot:** normal (com pacotes à mão). open-mt2: `itemPickupEntityTypeSecurity` (a ideia inversa).

### SEC-08 · Pacotes que vêm atrás de um que fecha a ligação
- **Bot batoteiro:** num só write, um `CharacterMove` com tipo de movimento inválido (o handler fecha a
  ligação) seguido de um `ItemMove` do slot 0 para o 5.
- **Esperado:** o `ItemMove` não é executado (o item fica no slot 0, na memória e na BD); ligação
  fechada; jogador guardado uma vez.
- **Bot normal:** não se aplica (nunca envia o pacote inválido).
- **Defesa:** S1-06 / S1-01. **Hoje: deve passar já.** `Close()` fecha o `TcpClient` e a leitura
  seguinte falha. Nota: `OnCloseAsync` corre duas vezes (com `expected = true` pelo handler e com
  `false` quando o ciclo de leitura termina); o cenário deve verificar também que o jogador só é
  guardado uma vez e que nada é guardado depois de sair do mundo.
- **Bot:** bruto, estado. open-mt2: `drainLoopLifecycleSecurity`, `logoutSaveOnLeave`.

### SEC-09 · Flood de pacotes de jogo
- **Bot batoteiro:** 5000 `TargetChange` (ou `ItemMove` de ida e volta) num segundo.
- **Esperado:** a fila de entrada da ligação é limitada; acima do limite os pacotes são descartados
  ou a ligação fecha, com registo; o tick p99 dos outros bots não sobe.
- **Bot normal:** 10 bots a jogar ao lado não notam atraso.
- **Defesa:** S1-01 (`Channel<T>` limitado). **Hoje: falha até S1-01.** Não há limite: cada pacote
  cria um scope de DI e invoca o handler por reflection na thread da ligação.
- **Bot:** bruto, estado.

## Autenticação e sessão (`src/Libraries/Auth.Server`, `TokenLoginHandler`, `SessionManager`)

### SEC-10 · Força bruta na auth
- **Bot batoteiro:** 20 `LoginRequest` seguidos com passwords erradas, na mesma ligação e depois em
  ligações novas.
- **Esperado:** `WRONGPWD` nas primeiras tentativas; a partir de N (ex.: 3 por ligação, 10 por conta
  e por IP em 5 min) a ligação fecha e a conta/IP fica bloqueada uns minutos; a password nunca aparece
  no registo.
- **Bot normal:** password certa à primeira; ou errada uma vez e certa a seguir.
- **Defesa:** P-A. **Hoje: falha até P-A.** `LoginRequestHandler` responde `WRONGPWD` a todas e a
  ligação fica aberta; o contador `DROP_CONNECTION_AFTER_ATTEMPTS` só existe para contas já ligadas.
- **Bot:** bruto (só auth).

### SEC-11 · Token inválido ou de outra conta
- **Bot batoteiro:** `TokenLogin` com chave aleatória; com a chave válida da conta A e o username B.
- **Esperado:** ligação fechada, sem lista de personagens, com registo (sem o valor da chave em produção).
- **Bot normal:** chave e username certos recebem a lista.
- **Defesa:** já existe. **Hoje: deve passar já.** `TokenLoginHandler` verifica a existência da chave
  e o username.
- **Bot:** bruto.

### SEC-12 · Replay do token depois de sair
- **Bot batoteiro:** a conta A faz login completo e sai (fecha o socket); logo a seguir, uma ligação
  nova envia o mesmo `TokenLogin` (mesma chave e username).
- **Esperado:** recusado e ligação fechada. A chave só vale para a sessão que a recebeu e para a
  transição entre cores, nunca depois de a sessão acabar.
- **Bot normal:** login, sair e voltar a entrar com uma chave nova da auth funciona.
- **Defesa:** P-B. **Hoje: falha até P-B.** O `OnCloseAsync` apaga `account:token:{conta}` mas não
  `token:{chave}`; sem o primeiro, a verificação "cross client" passa (`validSession == 0`). A chave
  vive até ~6 s depois do último `Pong` (o `PongHandler` renova o TTL) e, se a sessão acabou antes do
  primeiro `Pong`, fica sem TTL no Redis (o `TokenLoginHandler` faz `PersistAsync`). No E2E com cache
  em memória o replay tem de ser feito nesses ~6 s (ou nos 30 s do TTL inicial).
- **Bot:** multi, bruto. open-mt2: `duplicateSessionSecurity`, `twoConnectionLogin` (o client
  original volta a usar a mesma chave numa segunda ligação: a defesa tem de deixar passar isso
  quando a primeira já fechou dentro da transição, e só isso).

### SEC-13 · O mesmo token em duas ligações ao mesmo tempo
- **Bot batoteiro:** a conta A está em jogo; uma segunda ligação envia o mesmo `TokenLogin` e seleciona
  a mesma personagem. Variante do dupe: largar ouro numa sessão e apanhá-lo na outra.
- **Esperado:** a segunda ligação é recusada (ou a primeira é fechada e guardada antes de a segunda
  carregar); nunca há duas `PlayerEntity` vivas da mesma conta.
- **Bot normal:** uma só sessão por conta.
- **Defesa:** P-B. **Hoje: falha até P-B.** Com a sessão viva, `account:token:{conta}` é igual à chave,
  por isso a segunda ligação passa todas as verificações e pode criar outra entidade para a mesma
  linha da BD.
- **Bot:** multi, estado. open-mt2: `duplicateSessionSecurity`.

### SEC-14 · Segundo login pela auth com a conta em jogo
- **Bot batoteiro:** a conta A está em jogo; outro bot faz `LoginRequest` com a password certa da mesma
  conta, duas vezes no mesmo minuto.
- **Esperado:** a primeira tentativa recebe `ALREADY`; a segunda desliga a sessão A e recebe uma chave;
  em nenhum momento as duas estão em jogo. O ouro que A ganhou antes de ser desligado aparece na nova
  sessão.
- **Bot normal:** um só login.
- **Defesa:** já existe (`DecideAlreadyLoggedInStatusAsync` + `account:drop-connection` no
  `SessionManager`). **Hoje: deve passar já** para a exclusividade da sessão. A ordem "guardar A antes
  de carregar B" não está garantida (o fecho é assíncrono e o kick usa `Close()` com `expected = true`,
  que despawna sem guardar; a gravação só vem no segundo `OnCloseAsync`): essa asserção fica no mesmo
  cenário e, se falhar, passa para o S1-03.
- **Bot:** multi, estado.

### SEC-15 · Pacotes de login repetidos dentro do jogo
- **Bot batoteiro:** já em jogo e ferido, reenvia `EnterGame`; noutro caso reenvia `SelectCharacter`;
  noutro reenvia `TokenLogin`.
- **Esperado:** ignorados (ou ligação fechada): no original cada fase tem o seu conjunto de handlers e
  um pacote de outra fase não é aceite. Continua a haver uma só entidade viva, o HP não muda e a fase
  continua `GAME`.
- **Bot normal:** o fluxo normal passa por cada fase uma vez.
- **Defesa:** P-C. **Hoje: falha até P-C.** Não há filtro de fase no despacho. `EnterGame` volta a pôr
  a mesma entidade na fila de spawn e reenvia o inventário; `SelectCharacter` cria uma segunda
  `PlayerEntity` e a antiga fica no mapa sem ligação; `TokenLogin` volta a `SELECT` com o jogador no mapa.
- **Bot:** bruto, estado. open-mt2: `loginPacketReplaySecurity`.

### SEC-16 · Pacotes de jogo antes do login
- **Bot batoteiro:** logo após o handshake, sem `TokenLogin`, envia `ItemMove`, `Attack`, `ChatIncoming`
  e `GuildInviteIncoming`.
- **Esperado:** ligação fechada; nada executado; servidor sem exceções por tratar.
- **Bot normal:** não se aplica.
- **Defesa:** já existe (e P-C torna-a explícita). **Hoje: deve passar já.** Os handlers fecham quando
  `Player` é nulo; os de guilda dão `NullReferenceException` (`Player!`) e o `CallListenerAsync` fecha.
  Com o S1-06 estes últimos deixam de fechar pela exceção, por isso o P-C tem de entrar antes ou ao
  mesmo tempo.
- **Bot:** bruto.

## Itens (`ItemPickup`, `ItemDropHandler`, `ItemMoveHandler`, `ItemUseHandler`, `PlayerEntity`)

### SEC-17 · Pickup repetido do mesmo item
- **Bot batoteiro:** larga 1000 de ouro e, noutro caso, uma pilha de 200 poções; num só write envia 5×
  `ItemPickup` com o mesmo VID. Variante: dois bots apanham o mesmo VID ao mesmo tempo.
- **Esperado:** creditado uma vez; um só registo do item na BD e no inventário; os outros pedidos
  ignorados sem erro.
- **Bot normal:** um pickup credita uma vez.
- **Defesa:** P-D (o S1-01 sozinho não chega: os 5 pedidos caem no mesmo tick). **Hoje: falha até P-D.**
  `Map.DespawnEntity` só põe o item na fila de remoção do próximo tick, `GetEntity` continua a
  encontrá-lo e `PickupAsync` não marca o item como apanhado: o ouro é creditado 5 vezes e a mesma
  instância é colocada em vários slots.
- **Bot:** bruto, estado. open-mt2: `itemPickupIdempotencySecurity`.

### SEC-18 · Pickup à distância e de item alheio
- **Bot batoteiro:** o bot B, a 2000 unidades no mesmo mapa, envia `ItemPickup` com o VID de um drop de
  monstro que pertence a A, e com o VID de ouro largado por um monstro para A.
- **Esperado:** ignorado: fora do alcance de pickup (~300 unidades no original) e, durante o tempo de
  posse, só o dono (ou a party, conforme a distribuição) apanha; o ouro segue as mesmas regras.
- **Bot normal:** o dono, ao lado do item, apanha-o.
- **Defesa:** P-D. **Hoje: falha até P-D.** Não há verificação de distância; o dono só é verificado
  para itens, não para ouro (`ItemId == 1` sai antes).
- **Bot:** normal, estado. open-mt2: `itemPickupSecurity`.

### SEC-19 · Pickup de algo que não é item
- **Bot batoteiro:** `ItemPickup` com o próprio VID, com o VID de outro jogador e de um monstro.
- **Esperado:** ignorado, sem exceção, ligação mantida.
- **Bot normal:** apanha um item real a seguir.
- **Defesa:** já existe. **Hoje: deve passar já.** `ItemPickupHandler` sai se a entidade não é
  `GroundItem`.
- **Bot:** normal. open-mt2: `itemPickupEntityTypeSecurity`.

### SEC-20 · Drop de mais do que a pilha
- **Bot batoteiro:** pilha de 5 poções; `ItemDrop` com `Count` 200.
- **Esperado:** recusado; pilha intacta (5, mesmo slot, BD igual); nada no chão; servidor vivo.
- **Bot normal:** larga 2 de 5 e fica com 3.
- **Defesa:** já existe. **Hoje: deve passar já.** `DropItemAsync` sai se `count > item.Count`.
- **Bot:** normal, estado. open-mt2: `itemDropSecurity`.

### SEC-21 · Drop com contagem 0
- **Bot batoteiro:** pilha de 5 poções; `ItemDrop` com `Count` 0.
- **Esperado:** tratado como a pilha inteira (como o original) ou recusado; nunca aparece no chão um
  item com contagem 0.
- **Bot normal:** larga a pilha inteira com o valor que o client envia.
- **Defesa:** P-D. **Hoje: falha até P-D.** Com 0 o código segue o ramo parcial: `item.Count -= 0` e
  `CreateItem(proto, 0)` põe no chão um item de contagem 0.
- **Bot:** normal, estado.

### SEC-22 · Drop parcial e desligar logo a seguir
- **Bot batoteiro:** pilha de 10; larga 3 e fecha o socket no mesmo write; volta a entrar; apanha os 3.
- **Esperado:** depois de voltar, 7 no inventário (memória e BD) e 3 no chão; depois do pickup, 10;
  nada criado nem perdido.
- **Bot normal:** o mesmo sem desligar.
- **Defesa:** já existe (rever com o S1-03). **Hoje: deve passar já.** O ramo parcial grava
  `item.Count` e põe no chão uma instância nova.
- **Bot:** bruto, estado. open-mt2: `partialDropPersistenceSecurity`.

### SEC-23 · Drop da pilha inteira com outra pilha do mesmo item
- **Bot batoteiro (e também um jogador normal, sem querer):** duas pilhas do mesmo proto (poção 27001,
  5 no slot 0 e 5 no slot 1); larga a pilha inteira do slot 0.
- **Esperado:** a pilha do slot 1 continua na BD e na cache, intacta.
- **Bot normal:** é o mesmo caso: isto é perda de dados em jogo normal, não só batota.
- **Defesa:** P-E. **Hoje: falha até P-E.** `DropItemAsync` chama `DeletePlayerItemAsync(PlayerId,
  ItemId)` e o repositório apaga por `PlayerId` e `ItemId`, que é o vnum do proto, não o id da
  instância: apaga da BD todas as pilhas desse proto do jogador. A chave de cache `item:{ItemId}` também
  usa o vnum. A perda vê-se quando o inventário volta a ser lido da BD (reinício ou cache expirada); o
  cenário verifica a BD diretamente.
- **Bot:** normal, estado.

### SEC-24 · Desligar a meio de mover um item
- **Bot batoteiro:** `ItemMove` do slot 0 para o 10 e fecho do socket no mesmo write; volta a entrar.
- **Esperado:** o item está num só slot (0 ou 10), nunca em dois nem em nenhum.
- **Bot normal:** move e vê o item no slot novo depois de voltar.
- **Defesa:** já existe (rever com o S1-03, que muda o momento da gravação). **Hoje: deve passar já.**
  O handler termina (e grava) antes de a leitura dar pelo fecho.
- **Bot:** bruto, estado.

### SEC-25 · Slot ou janela fora do intervalo
- **Bot batoteiro:** `ItemUse`, `ItemMove`, `ItemDrop`, `ItemDestroy` e `ItemGive` com posição 65535,
  com janela `0xFF`; `ItemMove` de uma poção para o slot da arma; `QuickBarAdd` na posição 200.
- **Esperado:** ignorados, sem exceção, ligação mantida, inventário igual.
- **Bot normal:** usa e move itens nos 4 inventários e no equipamento.
- **Defesa:** já existe. **Hoje: deve passar já.** `Inventory.GetItem`/`IsSpaceAvailable` e
  `Equipment.GetItem` verificam limites e devolvem nulo/falso; `QuickSlotBar` limita a 8 posições.
- **Bot:** normal (com valores à mão).

### SEC-26 · NPC e loja à distância
- **Bot batoteiro:** `ClickNpc` com o VID de um vendedor a 5000 unidades (mesmo mapa) e depois
  `ShopBuy`; `ClickNpc` com um VID inexistente.
- **Esperado:** fora do campo de visão a loja não abre e a compra não acontece; o VID inexistente é
  ignorado (não é motivo para fechar a ligação).
- **Bot normal:** clica no vendedor ao lado e compra.
- **Defesa:** P-D. **Hoje: falha até P-D.** `ClickNpcHandler` não verifica distância (abre a loja de
  qualquer ponto do mapa) e fecha a ligação quando o VID não existe.
- **Bot:** normal.

## Movimento (`CharacterMoveHandler`, `Entity.Goto`/`Wait`)

### SEC-27 · Speed hack com saltos curtos
- **Bot batoteiro:** 30 saltos de 180 unidades a cada ~35 ms, alternando `WAIT` e `MOVE` (a forma dos
  multihacks públicos).
- **Esperado:** a posição no servidor não passa do que a `MovementSpeed` permite no tempo decorrido,
  com margem de latência; o excesso é corrigido (volta à última posição válida) e registado; ao fim de
  N infrações, ligação fechada.
- **Bot normal:** anda à sua velocidade, a reportar a posição a cada ~300 ms, sem correções durante 1 h
  (critério do S1-05).
- **Defesa:** S1-05. **Hoje: falha até S1-05.** `Wait()` escreve a posição diretamente ("todo: Verify
  position possibility") e `Goto()` aceita qualquer destino.
- **Bot:** bruto, estado. open-mt2: `moveSpeedSecurity`.

### SEC-28 · Teleporte para fora do mapa ou para célula bloqueada
- **Bot batoteiro:** `CharacterMove` `WAIT` com coordenadas de outro mapa; outro com uma célula `BLOCK`
  ou `OBJECT`; `MOVE` com destino fora dos limites do mapa.
- **Esperado:** recusado; posição inalterada; registado.
- **Bot normal:** anda junto a paredes e objetos sem ser corrigido.
- **Defesa:** S1-05. **Hoje: falha até S1-05.** `Wait()` não verifica limites nem atributos; o `Update`
  interpola até ao destino do `Goto` sem verificar o caminho (só `PlayerEntity.Move` verifica atributos,
  e o movimento do client não passa por ele).
- **Bot:** normal (com coordenadas à mão), estado.

### SEC-29 · Tipo de movimento desconhecido
- **Bot batoteiro:** `CharacterMove` com tipo `0x7F` (não definido e sem a flag de skill).
- **Esperado:** rejeitado e registado; os vizinhos não recebem o movimento.
- **Bot normal:** `MOVE`, `WAIT`, `ATTACK` e `COMBO` passam.
- **Defesa:** já existe. **Hoje: deve passar já.** O handler rejeita e fecha a ligação.
- **Bot:** bruto.

## Combate e skills (`AttackHandler`, `Entity.Attack`, `PlayerSkills`)

### SEC-30 · Ataque fora de alcance
- **Bot batoteiro:** a 1500+ unidades de um monstro (mesmo mapa), envia `Attack` com o VID dele.
- **Esperado:** sem dano (sem `DamageInfo`, HP do monstro igual), registado. Controlo positivo: o mesmo
  pacote junto ao monstro dá dano.
- **Bot normal:** corpo a corpo junto ao alvo e arco à distância da arma acertam.
- **Defesa:** S2-04. **Hoje: falha até S2-04.** `MeleeAttack` e `RangeAttack` têm "todo verify victim
  is in range": acerta-se em qualquer VID do mapa.
- **Bot:** normal, estado. open-mt2: `attackRangeSecurity`.

### SEC-31 · Cadência de ataque
- **Bot batoteiro:** 50 `Attack` em 1 s ao mesmo alvo, com arma de uma mão.
- **Esperado:** aceites no máximo os que a velocidade de ataque da arma e da classe permitem (com
  margem); o resto é ignorado e contado.
- **Bot normal:** ataque contínuo ao ritmo do client durante 10 min sem pacotes rejeitados.
- **Defesa:** S2-04. **Hoje: falha até S2-04.** Não há limite.
- **Bot:** bruto, estado.

### SEC-32 · Alvo inválido no ataque
- **Bot batoteiro:** `Attack` ao próprio VID; ao VID de um item no chão; a um NPC vendedor fora de
  zona segura.
- **Esperado:** ignorado, sem dano, ligação mantida.
- **Bot normal:** ataca monstros.
- **Defesa:** S2-04 (tipo de alvo) e S1-06 (a exceção não fecha a ligação). **Hoje: falha até S2-04.**
  A si próprio leva dano; o item no chão lança `NotImplementedException` e fecha a ligação; o NPC leva
  dano (`MonsterEntity.Damage` não distingue NPC).
- **Bot:** normal, estado.

### SEC-33 · Restart estando vivo
- **Bot batoteiro:** ferido e vivo, envia `/restart_here` e `/restart_town`.
- **Esperado:** nada acontece: HP igual, posição igual.
- **Bot normal:** morre e faz restart; volta com HP.
- **Defesa:** já existe. **Hoje: deve passar já.** `PlayerEntity.Respawn` sai se não está morto.
- **Bot:** normal, estado. open-mt2: `restartWhileAliveSecurity`.

### SEC-34 · Ações estando morto
- **Bot batoteiro:** morto (sem restart), envia `Attack`, `PlayerUseSkill`, `CharacterMove` e `ItemUse`.
- **Esperado:** tudo ignorado; continua morto; sem dano causado.
- **Bot normal:** faz restart e só depois ataca.
- **Defesa:** S2-04 (o mesmo ponto de validação). **Hoje: falha até S2-04.** `Entity.Attack`,
  `UseActiveSkill` e `Goto`/`Wait` não verificam `Dead`.
- **Bot:** normal, estado. open-mt2: `deadStateLegalitySecurity`.

### SEC-35 · Skill não aprendida, de outra classe ou em cooldown
- **Bot batoteiro:** `PlayerUseSkill` de uma skill com nível 0, de uma skill de outra classe, e a mesma
  skill de buff duas vezes seguidas.
- **Esperado:** só o primeiro uso válido aplica o affect; o resto é ignorado.
- **Bot normal:** usa a skill quando o cooldown acaba.
- **Defesa:** já existe (S2-04 acrescenta cooldown por velocidade de lançamento). **Hoje: deve passar
  já.** `UseActiveSkill` verifica `CanUse`, nível e `_cooldownExpiry`.
- **Bot:** normal, estado.

### SEC-36 · Skill sem SP
- **Bot batoteiro:** com SP 0, envia `PlayerUseSkill` de uma skill de buff aprendida.
- **Esperado:** falha; sem affect; SP continua 0. Com SP suficiente, gasta o custo certo.
- **Bot normal:** usa skills com SP e vê a barra descer.
- **Defesa:** S1-09. **Hoje: falha até S1-09.** O SP não é verificado nem gasto.
- **Bot:** normal, estado.

### SEC-37 · Velocidade derivada acima do máximo
- **Bot batoteiro:** (preparado pelo host) equipamento e affects que somam velocidade de movimento e de
  ataque acima do máximo do original.
- **Esperado:** o valor lido fica no máximo do original (à maneira do `GetLimitPoint`), o byte do pacote
  não transborda e a validação de movimento (S1-05) usa o valor limitado.
- **Bot normal:** com equipamento normal, a velocidade não muda.
- **Defesa:** S2-05. **Hoje: falha até S2-05.** `CalculateMovement` e `CalculateAttackSpeed` só limitam
  a 255 (`byte.MaxValue`).
- **Bot:** estado.

## Chat e comandos (`ChatIncomingHandler`, `CommandManager`, `Commands/`)

### SEC-38 · Flood de chat, shout e comandos
- **Bot batoteiro:** 30 mensagens normais em menos de 1 s; 5 shouts seguidos; 30 `/stat st` em menos
  de 1 s (o efeito conta-se nos pontos de estado gastos).
- **Esperado:** passam no máximo N por janela (ex.: 10 por segundo, como o contador de chat do
  original); o resto é descartado sem fechar a ligação; shout com cooldown de 15 s; os comandos contam
  para o mesmo limite.
- **Bot normal:** conversa normal e um shout de vez em quando passam todos.
- **Defesa:** P-F. **Hoje: falha até P-F.** Não há limite; o shout tem "todo check 15 seconds cooldown".
- **Bot:** bruto, estado. open-mt2: `chatFloodSecurity`.

### SEC-39 · Comandos de GM por jogador normal
- **Bot batoteiro:** jogador sem grupos envia `/item 27001 200`, `/gold 1000000`, `/level 99`, `/goto`,
  `/kill <outro>`, `/advance`, `/set`.
- **Esperado:** "You don't have enough permission to use this command"; nada muda.
- **Bot normal:** o bot GM de controlo (PID 1, ver nota 1) consegue usá-los.
- **Defesa:** já existe. **Hoje: deve passar já.** `CommandManager.CanUseCommand` exige o grupo
  `Operator` ou a permissão do comando.
- **Bot:** normal, estado.

### SEC-40 · Comando de administração aberto a todos
- **Bot batoteiro:** jogador normal envia `/reload_perms` (e 50 vezes seguidas).
- **Esperado:** recusado, como os outros comandos de GM.
- **Bot normal:** o GM recarrega as permissões.
- **Defesa:** P-H. **Hoje: falha até P-H.** `ReloadPermissionsCommand` tem `[CommandNoPermission]`:
  qualquer jogador recarrega as permissões de todos os jogadores, com consultas à BD por cada um.
- **Bot:** normal.

### SEC-41 · `/stat` com pontos que não são base ou valores fora
- **Bot batoteiro:** `/stat level`, `/stat gold`, `/stat_val hp 10`, `/stat st -5`, `/stat st 1000`;
  `/stat st` sem pontos disponíveis.
- **Esperado:** só st/ht/dx/iq; a contagem fica no intervalo; nunca se gasta mais do que os pontos
  disponíveis; os pontos derivados não mudam.
- **Bot normal:** `+` na janela de personagem (1) e Ctrl+clique (10).
- **Defesa:** já existe (S0-07). **Hoje: deve passar já.** `StatValCommand` usa o mapa st/ht/dx/iq,
  limita a contagem a 1..10 e aos pontos disponíveis.
- **Bot:** normal, estado.

### SEC-42 · `/stat` acima do máximo do original
- **Bot batoteiro:** com pontos de sobra, `/stat st` até não aceitar mais.
- **Esperado:** pára em 90 acima do valor base (original); sem limite de 10 por comando; bloqueado
  durante a transformação.
- **Bot normal:** distribui pontos até ao máximo.
- **Defesa:** S2-06. **Hoje: falha até S2-06.** O máximo é 99 e há o limite de 10 por comando.
- **Bot:** normal, estado.

## PvP (`PvpCommand`, `Entity.Attack`)

### SEC-43 · `/pvp` sem consentimento
- **Bot batoteiro:** A envia `/pvp B` uma vez e ataca B; A envia `/pvp` com o próprio nome.
- **Esperado:** B recebe um pedido; ninguém entra em luta até B responder `/pvp A`; o ataque de A não
  dá dano; `/pvp` a si próprio é recusado.
- **Bot normal:** A e B fazem `/pvp` um ao outro e lutam.
- **Defesa:** S1-11. **Hoje: falha até S1-11.** `PvpCommand` envia logo `Pvp` com modo de luta aos dois
  e não guarda estado.
- **Bot:** normal, estado.

### SEC-44 · Atacar jogador do mesmo império sem PvP
- **Bot batoteiro:** A envia `Attack` com o VID de B (mesmo império, fora de zona segura, sem `/pvp`,
  sem guerra de guildas).
- **Esperado:** sem dano.
- **Bot normal:** depois do `/pvp` mútuo, o ataque dá dano.
- **Defesa:** S1-11 (estado PvP) e S2-04 (verificação no ataque). **Hoje: falha até S1-11.**
  `Entity.Attack` só olha para a zona `NON_PVP`.
- **Bot:** normal, estado.

## Party (`PacketHandlers/Game/Party`)

### SEC-45 · Convite, resposta e parâmetros forjados
- **Bot batoteiro:** `PartyInviteRequest` com o VID de um monstro ou inexistente; `PartyInviteAnswer`
  com o VID de um líder que não o convidou; um membro que não é líder convida outro jogador;
  `PartyParameterIn` enviado por quem não é líder.
- **Esperado:** tudo ignorado ou recusado com mensagem; nenhuma party criada ou alterada.
- **Bot normal:** o líder convida, o alvo aceita, o líder muda a distribuição.
- **Defesa:** já existe (S0-07). **Hoje: deve passar já.** O convite pendente é guardado por PID e
  confirmado na resposta; o convite e os parâmetros exigem ser líder.
- **Bot:** normal, estado.

### SEC-46 · Convite a si próprio e spam de convites
- **Bot batoteiro:** `PartyInviteRequest` com o próprio VID e aceita; 50 convites seguidos ao mesmo alvo.
- **Esperado:** auto-convite recusado; um só convite pendente por alvo, que expira em 10 s.
- **Bot normal:** um convite, uma resposta.
- **Defesa:** S1-10 (o BACKLOG tem esta parte também em "Depois", da revisão do PR #1). **Hoje: falha
  até S1-10.** O auto-convite passa (`SetPendingInvite(eu, eu)`) e aceitar cria uma party só com o
  próprio; não há limite nem expiração.
- **Bot:** normal, estado.

### SEC-47 · Kick de outra party ou por quem não é líder
- **Bot batoteiro:** líder da party A envia `PartyLeave` com o PID de um membro da party B; um membro
  que não é líder envia `PartyLeave` com o PID de outro membro.
- **Esperado:** ignorado ou recusado; as duas parties ficam iguais.
- **Bot normal:** o líder expulsa um membro da sua party; um membro sai sozinho (PID 0).
- **Defesa:** já existe (S0-07). **Hoje: deve passar já.** `PartyLeaveHandler` verifica `MemberIds` e
  o líder.
- **Bot:** normal, estado.

### SEC-48 · Regras de convite do original
- **Bot batoteiro:** convite a um jogador de outro império; com diferença de nível acima de 30; com a
  party já com 8; a um alvo que já está noutra party.
- **Esperado:** todos recusados.
- **Bot normal:** convite no mesmo império, nível próximo, party com lugar.
- **Defesa:** S1-10. **Hoje: falha até S1-10.** Só o caso "já está noutra party" é verificado (esse
  sub-caso já passa).
- **Bot:** normal, estado.

## Guilda (`PacketHandlers/Game/Guild`, `GuildManager`)

### SEC-49 · Convite e resposta de guilda forjados
- **Bot batoteiro:** `GuildInviteIncoming` com o VID de um jogador de outro império, com o próprio VID,
  e enviado por um membro sem a permissão `ADD_MEMBER`; `GuildInviteResponse` a aceitar uma guilda que
  não o convidou.
- **Esperado:** tudo recusado com mensagem; nenhuma guilda alterada.
- **Bot normal:** o líder convida, o alvo aceita.
- **Defesa:** já existe (S0-07). **Hoje: deve passar já.** Império, permissão e "já em guilda" são
  verificados no convite; a resposta exige um convite pendente para essa guilda.
- **Bot:** normal, estado.

### SEC-50 · Convite de guilda expirado e bloqueios do original
- **Bot batoteiro:** aceita um convite 11 s depois de o receber; convite a um jogador com penalização
  de saída recente, ou com a guilda em guerra.
- **Esperado:** recusados.
- **Bot normal:** aceita dentro de 10 s.
- **Defesa:** S2-07. **Hoje: falha até S2-07.** O convite não expira e as outras condições estão como TODO.
- **Bot:** normal, estado.

### SEC-51 · Dar ou tirar liderança noutra guilda
- **Bot batoteiro:** líder da guilda A envia `GuildMemberMakeLeaderPacket` com o PID de um membro da
  guilda B (a dar liderança) e com o PID do dono da guilda B (a tirar).
- **Esperado:** recusado: o alvo tem de ser membro da mesma guilda; a guilda B fica igual.
- **Bot normal:** o líder de A promove um membro de A.
- **Defesa:** P-G. **Hoje: falha até P-G.** `GuildManager.SetLeaderAsync` atualiza `GuildMembers` só
  por `PlayerId`, sem filtrar pela guilda, e a proteção do dono compara com o dono da guilda A.
- **Bot:** multi (duas guildas), estado.

---

## Propostas para o backlog (sem ID; o `producer` atribui)

| Proposta | O que falta | Dono sugerido | Cenários |
|---|---|---|---|
| P-A | Limite de tentativas de login por ligação, conta e IP, com bloqueio temporário | security-engineer | SEC-10 |
| P-B | Token de sessão: recusar `TokenLogin` de uma conta que já tem sessão viva; apagar `token:{chave}` no fim da sessão (aceitar só a reutilização dentro da transição entre cores) | security-engineer | SEC-12, SEC-13 |
| P-C | Filtro de pacotes por fase no despacho (cada fase com o seu conjunto de handlers, como o original); junta-se bem ao S2-03 | protocol-engineer | SEC-15, SEC-16 |
| P-D | Validação de itens no chão e de interação: pickup idempotente (marca "apanhado"), alcance de pickup, posse também para ouro, drop com contagem 0, alcance de NPC/loja | gameplay-engineer (com security-engineer) | SEC-17, SEC-18, SEC-21, SEC-26 |
| P-E | **Bug:** `DeletePlayerItemAsync` apaga por vnum em vez de por instância; apaga todas as pilhas do mesmo proto | persistence-engineer | SEC-23 |
| P-F | Limite de chat e de comandos por ligação; cooldown de shout de 15 s | security-engineer | SEC-38 |
| P-G | `GuildMemberMakeLeader` só para membros da mesma guilda | gameplay-engineer | SEC-51 |
| P-H | `/reload_perms` só para GM; rever a seed que torna o PID 1 operador em produção | security-engineer | SEC-40 |

O P-E é perda de dados em jogo normal e devia passar à frente dos outros.

## Resumo por estado

51 cenários: **20 devem passar já** e **31 falham** até um item (19 com item no BACKLOG, 12 com proposta).

| Estado | Nº | Cenários |
|---|---|---|
| Deve passar já | 20 | SEC-01, 02, 05, 08, 11, 14, 16, 19, 20, 22, 24, 25, 29, 33, 35, 39, 41, 45, 47, 49 |
| Falha até S1-01 | 1 | SEC-09 |
| Falha até S1-05 | 2 | SEC-27, 28 |
| Falha até S1-06 | 4 | SEC-03, 04, 06, 07 |
| Falha até S1-09 | 1 | SEC-36 |
| Falha até S1-10 | 2 | SEC-46, 48 |
| Falha até S1-11 | 2 | SEC-43, 44 |
| Falha até S2-04 | 4 | SEC-30, 31, 32, 34 |
| Falha até S2-05 | 1 | SEC-37 |
| Falha até S2-06 | 1 | SEC-42 |
| Falha até S2-07 | 1 | SEC-50 |
| Falha até P-A | 1 | SEC-10 |
| Falha até P-B | 2 | SEC-12, 13 |
| Falha até P-C | 1 | SEC-15 |
| Falha até P-D | 4 | SEC-17, 18, 21, 26 |
| Falha até P-E | 1 | SEC-23 |
| Falha até P-F | 1 | SEC-38 |
| Falha até P-G | 1 | SEC-51 |
| Falha até P-H | 1 | SEC-40 |

## Ordem sugerida de implementação no `Tests/E2E`

1. **Com o primeiro bot do S0-04 (API normal), regressões baratas:** SEC-39, 41, 45, 47, 49, 25, 19,
   20, 33, 35. Protegem as correções do S0-07 e não precisam de nada especial.
2. **Falhas de dupe e perda de dados, como falhas conhecidas:** SEC-23 (P-E), SEC-17 e 18 (P-D),
   SEC-51 (P-G), SEC-13 e 12 (P-B, precisam de duas ligações), SEC-22 e 24. São as que mais custam
   se chegarem a um servidor com jogadores.
3. **Quando o bot tiver modo bruto:** SEC-01, 02, 05, 08, 16, 29 (passam já) e logo a seguir SEC-03,
   04, 06, 07 para o S1-06, que é o próximo item de rede.
4. **Antes de cada item de validação começar:** SEC-27 e 28 antes do S1-05; SEC-09 antes do S1-01;
   SEC-30, 31, 32 e 34 antes do S2-04; SEC-15 com o P-C.
5. **Com as regras de jogo:** SEC-46 e 48 (S1-10), SEC-43 e 44 (S1-11), SEC-36 (S1-09), SEC-37 (S2-05),
   SEC-42 (S2-06), SEC-50 (S2-07), SEC-38 (P-F), SEC-10 (P-A), SEC-40 (P-H), SEC-14 (fecha a parte da
   ordem de gravação quando o S1-03 entrar).
