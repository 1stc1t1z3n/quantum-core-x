# Registo de movimentos de itens e yang

Responde a duas perguntas: de onde veio este item, por quem passou e onde acabou; e porque é que o yang deste jogador
mudou. Item de backlog S2-48.

## O registo

Duas tabelas na base do jogo, só de acrescentar (nenhum código altera ou apaga linhas, a não ser a tarefa de
retenção abaixo). Sem chaves estrangeiras: o item apagado e o personagem apagado deixam o seu rasto.

`ItemMovements`

| Coluna | Significado |
|---|---|
| `Id` | sequência; a ordem das linhas é a ordem em que a base as escreveu |
| `At` | data (UTC) do lote que a escreveu |
| `Reason` | motivo (tabela abaixo) |
| `OperationId` | junta as linhas da mesma troca, melhoria, compra, venda (vazio nos totais) |
| `ItemId`, `Vnum`, `PreviousVnum` | o item; o vnum anterior quando o item se transformou noutro |
| `Count`, `Events` | quantidade; nº de mudanças somadas (1 numa linha normal) |
| `FromPlayerId`, `ToPlayerId` | de quem e para quem; nulo: do chão ou do nada / para o chão ou para lado nenhum |
| `RelatedItemId` | o item de que este foi dividido (pilha largada em parte: a linha de quem apanha a parte aponta para a pilha de origem); nulo nos restantes |

`YangMovements`: `Id`, `At`, `Reason`, `OperationId`, `PlayerId`, `Delta` (com sinal), `BalanceAfter`, `Events`.

Cada linha de item diz o que saiu de um dono e o que chegou a outro, por isso para cada item e jogador a soma do que
entrou menos o que saiu é o que a base tem. Para o yang, o saldo inicial mais os `Delta` é o saldo da base. Um teste por
propriedades verifica as duas somas com mudanças aleatórias e com uma primeira tentativa recusada.

## Motivos (números fixos, nunca reutilizados)

| N | Motivo | N | Motivo |
|---|---|---|---|
| 0 | `Unspecified`: um fluxo não disse porquê (um teste falha; em produção a linha escreve-se na mesma e há um aviso e um contador) | 9 | `Quest` |
| 1 | `PickedUp` | 10 | `GmCommand` |
| 2 | `Dropped` | 11 | `Expired` |
| 3 | `ShopBought` | 12 | `CharacterDeleted` |
| 4 | `ShopSold` | 13 | `StackMerged` (reservado) |
| 5 | `Trade` | 14 | `Destroyed` |
| 6 | `UpgradeSuccess` (melhoria e refinação que dá) | 16 | `YangPickedUp` (em totais) |
| 7 | `UpgradeFailed` (o item destruído) | 17 | `YangDropped` |
| 8 | `Used` (em totais; uma linha com o id se o item tem bónus ou sockets, ou é pedra, livro, transformação, traje, arma ou armadura) | 18 | `PlayerCommand` |

`Used` em totais só vale para consumíveis simples: uma poção, uma seta. Pedras, livros, itens com bónus ou sockets escrevem uma linha com o id, porque são o que uma investigação procura. O motivo 0 conta-se sempre (`WriteBehindUnspecifiedMovements`) e o log leva um só aviso por minuto, com quantos houve desde o anterior e o último.

Um item que um monstro largou não tem linhas antes do `PickedUp`; um que um jogador largou tem o `Dropped` antes,
porque o item largado conserva o seu id no chão.

## O mesmo commit

O registo escreve-se **na transação do próprio movimento**, pelo consumidor da fila de escrita
(`WriteBehindQueue`, ADR-003). O consumidor já lê o estado das linhas que vai escrever; compara-o com cada alteração do
lote, pela ordem em que foram feitas (um largar e um apanhar no mesmo lote são duas linhas), e junta as linhas ao mesmo
`SaveChanges`. Ou existem a alteração e a linha, ou nenhuma: se a base recusa a linha recusa o lote (dead letter, como
qualquer outra recusa), e se o processo morre a meio a transação não chegou ao commit. Testes:
`LineRefused_TheChangeIsNotWrittenEither` (nos três providers) e `KilledBetweenTheItemAndItsLine_NeitherIsThere`.
Um lote repetido escreve cada linha uma vez (`RetriedBatch_WritesEachLineOnce`).

## Um só ponto de passagem

Os fluxos não escrevem linhas: abrem um âmbito `MoveScope.Begin(MoveReason.X)` (`CorePluginAPI`) onde começam e a fila
guarda o motivo com cada alteração que recebe dentro dele (um ponteiro; os motivos em totais partilham um só objeto, mas mudar uma `AsyncLocal` aloca sempre um pouco, como qualquer mudança do contexto de execução). Quem
esquece o âmbito não perde a linha: sai com motivo 0, e os testes de cada fluxo (e o E2E) falham com uma linha de
motivo 0. O que não é movimento (mudar de casa da mochila, equipar, atalhos) não escreve linha, seja qual for o motivo.
A mudança de dono, de quantidade, de vnum, o aparecer e o desaparecer são calculados pelo consumidor, não pelo fluxo.

Fluxos cobertos (cada um com um teste em `ItemDropPersistenceTests.Movements.cs`):

| Fluxo | Motivo | Onde |
|---|---|---|
| largar item (parte ou tudo) e apanhar | `Dropped`, `PickedUp` | `DropItemAsync`, `PickupAsync` |
| largar e apanhar yang | `YangDropped`, `YangPickedUp` | `DropGoldAsync`, `PickupAsync` |
| loja: comprar, vender | `ShopBought`, `ShopSold` | `Shop.BuyAsync`, `Shop.SellAsync` |
| troca (itens e yang dos dois lados) | `Trade` | `Trade.Complete` |
| melhoria (pedra, bónus, faixa) | `UpgradeSuccess` | `UseOneOnAsync` |
| refinação (sucesso ou destruição) | `UpgradeSuccess`, `UpgradeFailed` | `RefineAsync` |
| consumíveis e setas | `Used` | `UseAsync`, `UseArrow` |
| recompensa e entrega de missão | `Quest` | `Quest.CompleteAsync`, `TakeItemAsync` |
| item destruído pelo jogador | `Destroyed` | `DestroyItemAsync` |
| item expirado | `Expired` | `ExpireAsync` |
| comandos de GM (`/item`, `/gold`, `/give`, `/set`...) | `GmCommand` | `CommandManager.HandleAsync` |
| comandos de qualquer jogador (`[CommandNoPermission]`) | `PlayerCommand` | `CommandManager.HandleAsync` |
| personagem apagado | `CharacterDeleted` | `DbPlayerRepository.DeletePlayerAsync` |

`TakeItemAsync` e `DestroyItemAsync` usam o âmbito de quem os chama (a venda na loja, uma missão) e só abrem o seu se
não houver nenhum. Um plugin que dê itens ou yang fora destes fluxos abre o seu âmbito com o seu motivo; sem ele a linha
sai com motivo 0 (`docs/plugins/QUEBRAS-API.md`).

## Ruído e volume

Não valem uma linha cada: o yang de cada monstro e os consumíveis (poções, setas). Estes dois motivos
(`YangPickedUp`, `Used`) escrevem-se como **total por jogador, motivo e vnum por minuto** (`AggregateWindow`): uma linha
com a soma, o saldo final e `Events` (quantas mudanças). Um minuto porque é curto para investigar um incidente e reduz a
dezenas de vezes. O custo é que um crash perde o total do último minuto (a alteração do item ou do yang já está na base,
só falta a linha de total); ao parar o servidor os totais pendentes escrevem-se. Tudo o resto escreve uma linha.

Estimativa (por montar, não medida em produção): um jogador a farmar durante uma hora gera cerca de 100 `PickedUp`
(um por item com valor que apanha), 20 de loja, melhorias, trocas e largar, 60 totais de yang e 30 de consumíveis, ou
seja **cerca de 200 a 250 linhas por jogador e hora** (picos de 600). Com 70 bytes por linha e 3 a 4 índices, cerca de
250 bytes por linha na base: 500 jogadores durante 6 horas por dia dão 3000 horas de jogador, ~750 mil linhas e
~190 MB por dia. Por isso a retenção é configurável.

## Retenção e leitura

`Movements:RetentionDays` (por omissão **0, desligada**: nada se apaga). Com um valor, a tarefa
`MovementRetentionService` apaga as linhas mais antigas em lotes de `Movements:BatchSize` (2000) de hora a hora
(`Movements:Interval`), nunca numa só instrução.

Índices para as duas perguntas: por item `(ItemId, Id)`; por jogador e data `(FromPlayerId, At)` e `(ToPlayerId, At)` nos
itens, `(PlayerId, At)` no yang; `OperationId` para juntar uma operação. Sem índice pela data: a retenção lê as linhas mais antigas pelo id (a chave) e apaga o prefixo mais velho que o limite, por isso custa o tamanho do lote, nunca uma varredura (uma linha fora de ordem, como um total que abre uma janela, sai quando a cabeça da tabela a alcança). Menos dois índices por linha escrita. Migração nos três
providers (`AddMovementLog`). A leitura é feita por `IMovementRepository` (`GetItemTrailAsync`,
`GetPlayerItemMovementsAsync`, `GetYangMovementsAsync`, `GetOperationAsync`), só de leitura, para a futura API de gestão.
As tabelas de sanções e do registo de GM de outro item ficam à parte, na base de autenticação.

## Desempenho

Nada no tick além de pôr na fila: o âmbito é uma `AsyncLocal` e a alteração leva um ponteiro para o motivo (mais 8
bytes por alteração na fila). O cálculo e as linhas são do consumidor, na mesma transação. As linhas de um lote entram de uma vez (`AddRange`), não uma a uma. Medição (`Measure_TheQueueWithAndWithoutTheLogAsync`, SQLite, 3000 itens e 300 jogadores por corrida, 6 corridas alternadas, pior caso: todas as alterações geram linha, máquina com carga): até ao commit, 0,45 s sem registo contra 0,9 a 1,3 s com ele (2 a 2,8 vezes; antes 3 a 4 vezes, com cinco índices por tabela e uma entidade a cada vez). Pôr na fila continua abaixo de 1 µs por operação. Em contentores locais (MySQL 9.7.2 e PostgreSQL 17, a mesma carga, máquina com carga): MySQL 3,35 s sem registo contra 5,8 s com ele (1,7 vezes, cerca de 0,8 ms a mais por alteração em fila); PostgreSQL 1,08 s contra 1,67 s (1,6 vezes); SQLite 0,63 s contra 1,54 s. O custo absoluto no MySQL é dominado pelo commit do lote, não pelas linhas.

## Largar e apanhar em ciclo

Um jogador pode largar e apanhar o mesmo item `MAX_DROPS_PER_SECOND` (4) vezes por segundo: 8 linhas por segundo, cerca de 2 KB/s com índices (250 bytes por linha), 7 MB por hora e 170 MB por dia por conta que o faça sem parar. Não juntei as idas e voltas: para o fazer sem perder o caso de outro apanhar, a linha do `Dropped` teria de ficar retida em memória até se saber quem apanha, e um crash nesse intervalo deixaria o item apagado sem linha, que é o que este registo existe para evitar (a linha sai na mesma transação da alteração). Quem faz isto de propósito também o faz entre duas contas, e isso nunca se junta. O custo fica limitado pelo limite de largadas, a retenção (`Movements:RetentionDays`, desligada por omissão) apaga o que passa da idade e o arranque avisa quando uma tabela passa de `Movements:WarnRows` linhas (50 milhões; lê-se pelo intervalo dos ids, nunca com `COUNT`). O ciclo é também um sinal para a segurança, que o encontra por jogador e data.

## Fica de fora

- Dividir uma pilha ao largar parte dela: a linha do item de origem diz a quantidade que saiu e a do item novo (criada quando alguém o apanha) traz `RelatedItemId` com o id da origem. Uma parte que ninguém apanha não deixa linha própria.
- Os alertas sobre este registo (somas por tipo e dia) vêm depois.
- O motivo `StackMerged` está reservado: a junção de pilhas pelo cliente ainda não apaga a pilha de origem.
- Totais pendentes perdem-se se o processo morrer sem parar (ver acima).
