# Quebras da API de plugins

Este documento regista o que mudou na API que os plugins usam: o projeto `src/CorePluginAPI`, namespace
`QuantumCore.API`. Conta como quebra qualquer alteração que obrigue um plugin a mudar o código ou a ser
recompilado. Isso inclui:

- um membro removido ou renomeado;
- uma assinatura ou um tipo diferente;
- um membro novo numa interface que os plugins implementem;
- um parâmetro opcional novo (o código-fonte continua a compilar, mas o binário antigo deixa de encontrar o
  método).

As entradas começam no merge do upstream (#1, `d63dab4a`) e estão da mais recente para a mais antiga. Um PR
que mude o `CorePluginAPI` acrescenta aqui a sua entrada.

**Regra geral:** depois de atualizar o servidor, recompila os plugins contra o `CorePluginAPI` novo. Um plugin
compilado contra uma versão antiga pode falhar ao carregar ou dar `MissingMethodException` em runtime.

## Player language (PR 253)

The default of `GameConnection.Locale` goes from `en` to `pt` (it is set at login from the account, `Game:DefaultLanguage` when it never chose one), and the `/locale` command is gone: `/language pt|en` replaces it and is kept with the account.

## Management API (ADR-007): `ISanctionService`

- `ISanctionService.ApplyAsync` and `LiftAsync` gained the optional parameter `Guid? commandId`, **before** the `CancellationToken` (which is
  still the last one). The same `commandId` returns the same sanction, or `true` again, without repeating the effect. Whoever passes the
  token by position has to pass it by name (`token: ct`).
- New member on the interface: `ISanctionService.FindByCommandAsync(Guid commandId, CancellationToken)`, which returns the sanction given or
  lifted by that command, or null. Whoever implements the interface has to add it.
- `ApplyAsync` throws `KeyNotFoundException` for an account that does not exist (it used to fail with a `DbUpdateException`).

- `AccountData` gained `EmailConfirmed` (default `true`) and `DeletionDueAt`.
- New service `IStaffAccounts` (`CorePluginAPI`): the game server provides it, the auth server asks it.

## Estado persistente das missões (QM-03)

`QuestState` passa a `sealed`: um plugin que a estendia deixa de compilar. Deixou de ser uma classe vazia: tem nome de estado e flags inteiras (`SetName`, `TryTransition`, `GetFlag`,
`SetFlag`, `AddFlag`...), e o `QuestStateData` é novo. O `QuestState` ganha um construtor `(string questId,
QuestFlagBudget? budget = null)`; o sem argumentos continua e dá um estado que não se grava. `QuestAttribute` ganha o id
(`[Quest("sino_01")]`) e `Aliases`; sem id a missão funciona e o estado só vive na sessão. `IQuestManager` ganha
`InitializePlayer(IPlayerEntity, IReadOnlyCollection<QuestStateData>?)` com implementação por omissão (quem implementa a
interface não tem de mudar). `WriteBehindQueue.SaveQuestState` e `IQuestStateRepository` são novos; as tabelas
`PlayerQuests` e `PlayerQuestFlags` (migração `AddPlayerQuests`) chegam em SQLite, MySQL e PostgreSQL. Ver
`docs/design/quests/persistent-state.md`.

## Trocas entre jogadores

Sem quebra de binário. `EAntiFlags.GIVE` (`1 << 13`) passa a existir no `CorePluginAPI`: um item com esta flag não
vai para a janela de troca. O pacote CG 0x1B (`ExchangeRequest`) e o GC 0x2A (`ExchangeReply`) passam a estar
definidos. `PlayerEntity.IsHeld` passa a incluir os itens com uma escrita em curso (usar, largar, vender, colocar):
um plugin que mova ou apague itens por fora desses fluxos deve perguntar `IsHeld` primeiro.

## Melhoria de itens

Sem quebra de binário. Um item entregue aos ferreiros 20016, 20044, 20045, 20046 e 20091 abre a janela de melhoria e
já não chega ao evento de entrega das quests, mesmo com a melhoria desligada. Os pacotes CG 0x60 (`RefineRequest`) e
GC 0x77 (`RefineInformation`) passam a estar definidos.

## Headers 0xF6 e 0xF7 reservados à cifra (ADR-005)

Os headers `0xF6` (`CipherHello`, client para servidor) e `0xF7` (`CipherAccept`, servidor para client) pertencem à
negociação da cifra da ligação e estão registados nos servidores auth e game. Um plugin que registe um pacote com um
destes headers deixa de o receber: o servidor trata-os antes de qualquer handler (com a cifra `Off`, o `0xF6` fecha a
ligação como um header desconhecido). Se o teu plugin usa um deles, muda o header. Não há alteração de assinaturas no
`CorePluginAPI`.

## Doação de experiência à guilda

`IGuildManager.AddExperienceAsync(spenderId, guildId, amount)` recebe agora o id da guilda e devolve `Task<uint>` (a
experiência que a guilda tomou) em vez de `Task<GuildData>`. Se a transação falhar ao confirmar lança
`WriteOutcomeUnknownException`. A guilda toma só o que cabe até ao nível máximo e o chamador cobra só isso; um jogador sem guilda
dá 0. Para os dados da guilda a seguir, usa `GetGuildByIdAsync`. A leitura e a escrita são uma transação, por isso
duas doações ao mesmo tempo somam as duas.

## Número de sessão do personagem (ADR-003)

A base de dados só aceita as gravações de um personagem que venham da última sessão que o selecionou, com um core
ou vários. A coluna `Players.SessionNumber` (migração `AddPlayerSessionNumber`) sobe um em cada seleção de
personagem e mais nada a altera. **Atualiza todos os cores ao mesmo tempo, com o servidor parado:** não
arranques um core novo ao lado de um antigo.

- `IPlayerManager.BeginSessionAsync(uint)` e `IDbPlayerRepository.BeginSessionAsync(uint)` são novos: quem
  implementa estas interfaces tem de os acrescentar. Só o `SelectGameCharacterHandler` os chama, antes de ler o
  personagem.
- `IPlayerFactory.CreatePlayerAsync` ganha o parâmetro opcional `sessionNumber`: o binário antigo deixa de encontrar
  o método. O `PlayerEntity` ganha o mesmo parâmetro opcional no fim do construtor.
- `WriteBehindQueue`: todos os `Save*`/`Delete*` ganham o parâmetro opcional `PlayerSession? session` (mesmo
  aviso: binário antigo). `PlayerSession` é novo, um serviço `scoped`: o `PlayerEntity` liga-o ao seu scope, e o
  `ItemRepository`, o `DbPlayerRepository` e a `QuickSlotBar` usam o do scope onde foram criados. Quem grava
  sem sessão (um comando de GM, um plugin) é tratado como a última sessão desse jogador neste core, ou como a
  sessão 0 se o jogador não está aqui, e a sessão 0 só passa num personagem que nunca foi selecionado. Os
  comandos `/item`, `/give` e `/fullset` só atuam sobre jogadores deste core, por isso não mudam.
- O evento `WriteBehindQueue.PlayerDeadLettered` passa de `Action<uint>` a `Action<uint, long>` (jogador e número
  da sessão), e `ForgetDeadLetter(uint)` a `ForgetDeadLetter(uint, long = 0)`. Há um evento novo,
  `SessionSuperseded`, para a sessão cuja gravação foi recusada por haver uma seleção mais recente.
- Uma gravação de uma sessão antiga lança `DeadLetterException` a quem espera pelo commit (nada foi gravado, é
  seguro desfazer em memória), e a sessão é desligada sem gravar. Se a ligação à BD cair durante um commit e a
  repetição for recusada, lança a `WriteOutcomeUnknownException` (nova): não se sabe se a primeira tentativa
  gravou, por isso quem desfaz em memória quando apanha `DeadLetterException` (a apanha de itens, por exemplo)
  não a apanha e o item fica preso.
- Um `Teleport` chamado dentro de `PlayerEntity.BeginWriteUnit` já não leva a unidade para a gravação da saída.

## Sem quebra, mas muda comportamento

Estes PRs não obrigam a mudar código nem a recompilar, mas um plugin que dependa do comportamento antigo vê a
diferença.

- **S1-141: uma só saída do mundo por jogador.** O `IWorld.DespawnPlayerAsync` corre uma só vez por jogador: quem o
  chama outra vez recebe a mesma `Task`, que termina com o jogador gravado e fora do mapa. Um jogador que não está
  no mundo (ainda a carregar, por exemplo) não é gravado. Se a gravação falhar, o jogador sai do mapa na mesma, a
  ligação é fechada e a `Task` termina com a exceção.
- **Warp: grava primeiro, viaja depois.** O `IPlayerEntity.Teleport` (e o `Move` para fora do mapa) já não muda o
  `PositionX`/`PositionY`: o jogador fica onde é visto até sair do mundo, e o que se grava é o destino. O pacote
  `Warp` só é enviado depois de tudo estar na base de dados; se a gravação falhar, a sessão fecha sem `Warp`. Um
  segundo warp enquanto o primeiro decorre é ignorado. O `IGameConnection.WarpPending` só fica `true` nesse envio.
  O que uma quest ou um plugin der ou tirar ao jogador depois do `Teleport` pode não ficar gravado: faz essas
  alterações antes de o chamar.
- **#187: velocidades como no original.** A velocidade de movimento base de um jogador passa de 150 para
  100, como o `POINT_MOV_SPEED` do original: o client anda a 100/100 e não a 150/100. Os bónus de
  `MOV_SPEED`/`ATTACK_SPEED` somam-se em pontos (+10 dá 110) em vez de serem uma percentagem da base.
  - A constante `PlayerConstants.DEFAULT_MOVEMENT_SPEED` passa a 100. Um plugin compilado contra a versão antiga
    continua a ver 150 (é uma `const`, copiada para o plugin) até ser recompilado.
- **#176: `GetPoint` das velocidades sem limite.** O `IPlayerEntity.GetPoint(EPoint.ATTACK_SPEED)` e o
  `GetPoint(EPoint.MOVE_SPEED)` devolvem a soma inteira, como o `GetPoint` do original. O valor limitado (170 de
  ataque, 200 de movimento) e enviado ao client está no `AttackSpeed`/`MovementSpeed`. Um plugin que lia o
  `GetPoint` como a velocidade efetiva passa a usar essas propriedades.
- **#157: nomes únicos na BD, ignorando maiúsculas.**
  - Há um tipo novo, `QuantumCore.API.NameInUseException`.
  - O `IGuildManager.CreateGuildAsync` lança-o quando outra guild tem o mesmo nome sem contar maiúsculas (uma
    criação em corrida que a BD recusou). O mesmo vale para o `IPlayerManager.CreateAsync` do servidor.
  - A migração `UniqueNamesIgnoreCase` renomeia os nomes que já estavam duplicados para `nome~id` e mantém o id
    mais baixo. Quem guardou um nome antigo fora da BD vê o nome novo.
- **#152: strings dos pacotes em Windows-1252.** Todas as strings dos pacotes (e o `WriteString` e o
  `ReadNullTerminatedString` de `QuantumCore.Networking`) passam de ASCII para cp1252, a code page do client: "olá"
  já não chega como "ol?". Um char que o cp1252 não tem vai como '?'. O `IGuildManager.GetGuildByNameAsync` passa a
  ignorar maiúsculas em todos os providers (o MySQL já o fazia pela collation; o SQLite e o Postgres não).
- **#90 (`c99a80e8`): bytes no fio do `ServerStatusPacket` (0xD2).** O primeiro campo (`Size`) passou a levar
  o número de canais, como o original (`IsCount = true`), e não o tamanho do pacote. O código-fonte não muda,
  porque o `Size` continua a ser calculado. Quem lia ou montava estes bytes à mão vê agora outro valor.
- **#8 (`45e9148e`): skills de toggle.** O `IPlayerSkills.UseActiveSkill` numa skill de toggle que já está
  ativa desliga-a sem custo de SP e sem cooldown. Antes voltava a lançá-la e nunca gastava SP. Também passou a devolver `false`
  quando a skill não pode ser paga ou quando o buff não daria nada, e nesse caso não gasta SP.

## Gravações pela fila write-behind: skills e barra rápida

- `IPlayerSkills.PersistAsync()` foi substituído por `void Save()`: põe na fila uma cópia de cada skill, sem I/O,
  e dentro de uma unidade de escrita grava com ela. Quem chamava `await Skills.PersistAsync()` chama `Skills.Save()`.
- `IQuickSlotBar.PersistAsync()` mantém a assinatura, mas já não usa a cache nem um `DbContext` do jogador: põe a
  barra na fila e termina quando está gravada, ou lança `DeadLetterException` se a BD a recusou. O `LoadAsync` lê
  sempre da BD; a chave `player:quickbar:{id}` deixou de ser lida e pode ser apagada do Redis.
- `Skill.Clone()` é novo (sem quebra). O `IDbPlayerSkillsRepository.SavePlayerSkillAsync` foi removido: grava-se
  com `WriteBehindQueue.SaveSkill`.

## #203 (S1-137): nome genérico para o tipo de entidade pedra

- O membro 2 do enum `EEntityType` passou de `METIN_STONE` a `STONE`. O valor numérico não muda, nem os bytes
  dos pacotes.
- **Plugins:** no código-fonte, troca o nome antigo por `EEntityType.STONE`. Um plugin já compilado que só use o
  membro do enum continua a funcionar, porque guarda o valor e não o nome. Quem usa o nome como texto
  (`Enum.Parse`, `ToString()`, configuração) tem de o trocar também aí: não dá erro de compilação e só falha em
  runtime.

## S2-26: versão mínima do client

- **`IAuthConnection`** ganhou a propriedade `Version? ClientVersion { get; set; }`: a versão que um client nosso
  manda antes do login, ou null para o client original. Um plugin que implemente `IAuthConnection` tem de a
  acrescentar.
- Sem quebra, mas muda comportamento: o `AuthConnection` recusa o `LoginRequest` de uma versão abaixo de
  `Hosting:MinClientVersion` antes de qualquer handler, incluindo o handler de um plugin que substitua o
  `LoginRequestHandler`.

## #177: alinhamento (rank)

- Membros novos no `IPlayerEntity`: `Alignment` (`int`, o valor interno, entre −200000 e 200000) e
  `AddAlignment(int amount)`. Quem implementa a interface tem de os acrescentar.
- Propriedade nova `PlayerData.Alignment` (`int`).
- Extensão nova `PlayerExtensions.ShownAlignment()`, que devolve o valor que o client vê (um décimo do interno).

## #169 (S1-10): expiração do convite de grupo

- O `TryAddPendingInvite` ganhou o `out long invite`, que identifica o convite. O `IPartyManager` ganhou o
  `ExpireInvite(inviteeId, leaderId, invite)`. É o temporizador desse convite: tira-o quando este tem 10 s e
  devolve `TimeSpan.Zero`; quando é mais novo, devolve o tempo que lhe falta; quando já não existe (respondido,
  logout ou substituído por um convite novo), devolve `null`.
- O construtor do `PartyInviteHandler` ganhou o `EventSystem`.
- **Muda o comportamento:** as mensagens de grupo passam a PT-PT, com o prefixo `<Grupo>`. Um convite sem resposta
  avisa o líder aos 10 s ("X recusou o convite para o grupo."), como no original.
- **Plugins:** quem implementa o `IPartyManager` acrescenta o `ExpireInvite` e o `out` do `TryAddPendingInvite`;
  quem o chama passa o `out`.

## #185 (S2-04): arco e alcance das skills

- O `IPlayerSkills.UseActiveSkill` ganhou o parâmetro opcional `IEntity? target = null`, o alvo da skill. Com
  ele, uma skill com `TargetRange` é recusada (sem custo) quando o alvo está a `TargetRange + 50` ou mais, como no
  original. O código-fonte compila sem mudanças, mas um plugin compilado tem de ser recompilado.
- O `IEquipment` ganhou o `Arrow` (slot 9, `EquipmentSlot.ARROW`).
- **Muda o comportamento:** o `GetWearSlot` devolve o `EquipmentSlot.ARROW` para um item com o wear flag `ARROW`.
  Antes as flechas não se podiam vestir.
- Há um pacote novo, `AddProjectilePacket` (0x45, `HEADER_GC_ADD_FLY_TARGETING`).
- **Plugins:** quem implementa o `IEquipment` acrescenta o `Arrow`.

## #162 (SB-04): pacotes na biblioteca `QuantumCore.Protocol`

Os pacotes, o serializer e os tipos que os pacotes levam passaram para um assembly novo, `QuantumCore.Protocol`
(`src/Libraries/QuantumCore.Protocol`), que o servidor e os clients partilham. **Os namespaces não mudam** e os
bytes de cada pacote também não.

- **Saíram do assembly `CorePluginAPI`:**
  - os pacotes de jogo (`QuantumCore.API.Packets` e subnamespaces, `QuantumCore.Game.Packets.General`);
  - `PlayerConstants` e `GuildConstants`;
  - `WhisperType`;
  - estes enums de `QuantumCore.API.Game.Types.*`: `WindowType`, `EPlayerClassGendered`, `CharacterMovementType`,
    `ENameChangeStatus`, `EEmpire`, `ChatMessageType`, `EServerStatus`, `EPhase`, `GuildRankPermissions`,
    `ESkill`, `ESkillGroup`, `ESkillLevel`, `ESkillMasterType`, `EEntityType`, `ESpawnStateFlags`, `EPvpMode`,
    `EDamageFlags`.
- **Saíram de outros assemblies:**
  - os pacotes de login (`QuantumCore.Auth.Packets`) saíram do `QuantumCore.Auth.Server`;
  - `GcHandshake`, `GcPhase` (`QuantumCore.Core.Packets`) e `Xtea` (`QuantumCore.Core.Utils`) saíram do `Core`.
- **O assembly `Core.Networking` passou a ser o `QuantumCore.Protocol`** (namespace `QuantumCore.Networking`, sem
  mudanças). O gerador passou de `Core.Networking.Generators` a `QuantumCore.Protocol.Generators`.
- **Plugins:** o código-fonte compila sem mudanças, porque o `CorePluginAPI` referencia o `QuantumCore.Protocol`.
  Um plugin compilado tem de ser recompilado (os tipos mudaram de assembly), e quem referencia DLLs à mão
  acrescenta o `QuantumCore.Protocol.dll`.
- **Fora do `CorePluginAPI`:** o `IPacketLocationProvider` (em `Core`) ganhou o `GetPacketTypes(EDirection)`. Os
  pacotes de cada servidor vêm agora do `ProtocolPackets` e não do scan dos assemblies; o
  `GetPacketAssemblies()` fica só para os handlers.

## #167 (S2-07): convites de guilda com prazo

- `IGuildManager.TrackInvite` passa a devolver `bool`: `false` quando a guild já tem um convite vivo para o
  jogador (nada muda).
- `IGuildManager.ClearInvite(inviteeId)` passa a `ClearInvite(inviteeId, guildId)`: há um convite por guild e por
  jogador, como no original.
- `IGuildManager.AddMemberAsync` passa a devolver `Task<bool>`: `false` quando a guild está cheia (contado na mesma
  transação da escrita, com a linha da guild bloqueada) ou já não existe; nada muda nesse caso.
- **Muda o comportamento:** o `GetPendingInvite` deixa de encontrar um convite com mais de
  `GuildConstants.INVITE_TIMEOUT` (10 s, constante nova).
- **Plugins:** quem implementa o `IGuildManager` ajusta os três métodos; quem chama o `ClearInvite` passa a guild;
  quem chama o `AddMemberAsync` trata o `false` (guild cheia).

## #137 (F2-04): sash no slot 21

- O `IEquipment` ganhou o `Sash` (slot 21, `EquipmentSlot.COSTUME_SASH`).
- **Muda o comportamento:** a 5.ª parte do `Parts()` (a aparência que os outros veem) deixa de ir sempre a 0. Com
  uma sash vestida vale o vnum − 85000, mais 1000 a partir de 19 % de absorção.
- **Plugins:** quem implementa o `IEquipment` acrescenta o `Sash`.

## #133 (F2-05): duração dos fatos

- Valores novos no `ELimitType`: `PCBANG` 6, `REAL_TIME` 7, `REAL_TIME_START_FIRST_USE` 8 e
  `TIMER_BASED_ON_WEAR` 9, como no `item_length.h` do original.
- **Muda o comportamento:** um item com `REAL_TIME` ou `REAL_TIME_START_FIRST_USE` no proto passa a ter
  duração. O servidor escreve o fim no socket 0 (em segundos unix) e o número de usos no socket 1. Depois do fim
  apaga o item sozinho, no inventário ou no corpo.
- **Plugins:** um plugin que use os sockets 0 e 1 destes itens para outra coisa perde esses valores. O
  `TIMER_BASED_ON_WEAR` ainda não é tratado.

## #126 (F2-05): fatos de corpo, cabelo e arma

- O `IEquipment` ganhou o `CostumeWeapon` (slot 22, `EquipmentSlot.COSTUME_WEAPON`).
- Saíram a extensão `ItemInstance?.GetHairPartOffsetForClient(EPlayerClass)` e a classe `ItemConstants` (com os
  `HairPartIdOffsets`). O cabelo do fato passa a ser a forma do VALUE3 do proto, como no original, e fica no
  `PlayerData.HairPart`.
- Novo: `IPlayerEntity.Parts()` (extensão em `PlayerExtensions`), com a aparência que os outros veem: o fato de
  corpo por cima da armadura, o fato de arma por cima da arma e o cabelo pela forma.
- Valores novos nos enums: `EItemSubtype` (2 a 4), `ELimitType` (2 a 5) e `EItemType` (`ROD` 13, `PICK` 24).
- **Plugins:** quem implementa o `IEquipment` acrescenta o `CostumeWeapon`. Quem usava o
  `GetHairPartOffsetForClient` lê o `Player.HairPart` ou o `Parts()[3]`.

## #115 (S1-39): `CalculateAttackDamage` e `GetHitRate` removidos

- O `IPlayerEntity` perdeu o `CalculateAttackDamage(uint)` e o `GetHitRate()`. Nenhum código os chamava, e as
  fórmulas não eram as do original. O grau de ataque está no `GetPoint(EPoint.ATTACK_GRADE)`, calculado por job
  como no original.
- O `Job.AttackStatus` passa a vir configurado nos defaults: ST, DX, ST e IQ para guerreiro, ninja, sura e
  xamã.
- **Plugins:** quem chamava um destes métodos passa a usar o `GetPoint(EPoint.ATTACK_GRADE)`. Os mocks do
  `IPlayerEntity` deixam de os configurar.

## #105 (`9a8b4234`): sessões por core

- O `IRedisStore` (e com ele o `ICacheManager`) ganhou duas sobrecargas:
  - `SetAsync(string key, object item, TimeSpan expiry)`, que grava o valor e o TTL num só comando
    (o `SET` com prazo do Redis);
  - `DelIfEqualsAsync(string key, object value, string dependentKey, object dependentValue)`, que num só passo,
    e só enquanto `key` tiver `value`, apaga-a e apaga também `dependentKey` se esta tiver `dependentValue`.
    Devolve 0 se a primeira não bate certo, 1 se só ela foi apagada e 2 se foram as duas.
- **Quem implementa o `IRedisStore` ou o `ICacheManager`:** acrescentar as duas, com a mesma comparação em JSON
  do `ExpireIfEqualsAsync` do #100.
- **Mocks:** um substitute devolve 0 na sobrecarga nova do `DelIfEqualsAsync` e `null` no `SetAsync` com TTL.
  Se o teste precisa do efeito, configura-as.

## #102 (`4e3ecc3d`): `IEntity.NearbyEntities` sem boxing

- `IEntity.NearbyEntities` passou de `IReadOnlyCollection<IEntity>` a `NearbyEntityList`, um `readonly struct`
  que também implementa `IReadOnlyCollection<IEntity>`. O `foreach` usa o enumerador de struct da lista e
  deixa de alocar.
- **Plugins compilados:** recompilar. O tipo de retorno do getter mudou, por isso o binário antigo não o
  encontra.
- **Código-fonte:** o `foreach`, o `Count`, o `Contains` e o LINQ continuam a funcionar. Atribuir o valor a
  uma variável `IReadOnlyCollection<IEntity>` também compila, com boxing. Deixa de compilar o que só faz sentido
  com uma classe:
  - comparar com `null` (`NearbyEntities == null`);
  - usar `??`;
  - fazer `as` ou cast para uma classe (`as List<IEntity>`, `(List<IEntity>)NearbyEntities`).
- **Mocks (NSubstitute):** `entity.NearbyEntities.Returns(new NearbyEntityList(list))`, em que `list` é uma
  `List<IEntity>`.

## #100 (`6ca6a51a`): compare-and-act na cache

- O `IRedisStore` ganhou dois membros, `ExpireIfEqualsAsync(string key, object value, TimeSpan expiry)` e
  `DelIfEqualsAsync(string key, object value)`. Também ficam no `ICacheManager`, que herda do `IRedisStore`.
- **Quem implementa o `IRedisStore` ou o `ICacheManager`** (stores próprios, decorators de testes):
  - acrescentar os dois membros;
  - comparar o valor tal como o `SetAsync` o grava (em JSON);
  - fazer a comparação e a ação num só passo;
  - devolver 1 quando a ação é feita e 0 quando não é.
- **Mocks:** um substitute devolve 0 por omissão, o que se lê como "a chave não era a esperada". Se o teste
  precisa que a chave seja apagada ou renovada, configura estes dois membros.

## #98 (`6e5787ef`): inventário numa só query

- `IItemRepository.GetItemIdsForPlayerAsync(uint, WindowType)`, que devolvia `Task<IEnumerable<Guid>>`, foi
  substituído por `GetItemsForPlayerAsync(uint, WindowType)`, que devolve `Task<IReadOnlyList<ItemInstance>>`:
  as linhas da janela numa só query.
- Foram removidos:
  - a extensão `GetItemsAsync(ICacheManager, uint player, WindowType)`, que lia item a item da cache;
  - `ItemExtensions.ItemListKey`, que tinha sido acrescentado no #88. A lista em cache `items:<player>:<janela>`
    deixou de existir.
- **Migração:** chamar `itemRepository.GetItemsForPlayerAsync(playerId, window)`. Quem implementa o
  `IItemRepository` passa a implementar este método em vez do antigo.

## #95 (`14c929c1`): o tick só apaga a cache dos itens

- Foi removida a extensão `ItemInstance.CacheAsync(ICacheManager)`, que tinha sido acrescentada no #43. O tick
  deixou de gravar `item:<id>` (só o apaga), e a fila write-behind grava-o depois do commit.
- **Migração:** não escrever `item:<id>` a partir de um plugin. Depois de mudar um item, usar as extensões de
  persistência (que apagam a entrada) ou a fila.

## #81 (`23525380`): venda em quantidade

- `IShop.SellAsync(IPlayerEntity player, byte position)` ganhou `byte count = 0`. Recompilar. Quem implementa o
  `IShop` acrescenta o parâmetro.
- Valor novo no enum: `EPoint.GOLD_DOUBLE_BONUS = 84`.

## #79 (`18f3f188`): diálogos de quest

- Membros novos:
  - `IPlayerEntity.TakeItemAsync(ItemInstance item, byte count)`, que devolve `Task<bool>`;
  - `IQuest.Cancel()`.
- Quem implementa estas interfaces acrescenta-os.

## #75 (`9991e310`): motor de quests

- `IQuest.Answer(byte answer)` passou a devolver `bool` em vez de `void`. Recompilar. Quem implementa o
  `IQuest` devolve se a resposta foi aceite.
- Pacote novo `ScriptButton` (0x42, entrada).

## #74 (`befe3350`): sockets e bónus dos itens

- `ItemInstance` ganhou:
  - `Sockets`, um `int[]` com `SOCKET_COUNT = 3` posições;
  - `Attributes`, um `ItemAttribute[]` com `ATTRIBUTE_COUNT = 7` posições;
  - o tipo `ItemAttribute(byte Type, short Value)`.
- **Tipos dos pacotes:**
  - `SetItem.Sockets` e `ShopItem.Sockets` passaram de `uint[]` a `int[]`;
  - `ItemBonus.Value` passou de `ushort` a `short`.
- Os bytes no fio não mudam, mas o código que preenche estes campos tem de usar os tipos novos.

## #77 (`941ed555`): pacotes de guilda e de loja

- `GuildMemberAddPacket` deixou de ter `Sequence = true`, e o campo `Unused` passou de `byte` a `ushort`.
- `ShopItem.Price` passou de `ulong` a `uint`, como no client.
- `GuildNewsAddPacket` ganhou `SubHeaderOffset`.

## #71 (`2cfe8712`): subpacotes da loja

- O subheader de `ShopNoSpaceLeft` e de `ShopNotEnoughMoney` passou para o offset 1. Em ambos, o `Size`
  passou a ser calculado (`GetSize()`) e deixou de ter setter.
- **Migração:** não atribuir o `Size`.

## #68 (`5658fc6e`): `ItemDrop` com `Won`

- `ItemDrop` ganhou `Won` (`uint`) no campo 3, e o `Count` passou para o campo 4. A ordem dos campos mudou: um
  inicializador por nome continua a compilar, mas convém rever o código que monte este pacote.

## #66 (`e12d63e8`): drop de ouro assíncrono

- `IPlayerEntity.DropGold(uint)` passou a `Task DropGoldAsync(uint)`.
- **Migração:** `await player.DropGoldAsync(amount)`.

## #56 (`1bbebd98`)

- Membro novo `IPlayerEntity.RecalculateMaxHpSp()`.

## #43 (`838436fa`): venda atómica

- Membro novo `IItemRepository.SaveItemToDatabaseAsync(ItemInstance)`.
- O `PersistAsync` dos itens repõe o dono, a janela e a posição quando a gravação falha.

## #41 (`466d49ab`): HP e SP por nível

- Em `Job`, os campos `HpPerLevel` e `SpPerLevel` foram divididos em `HpPerLevelMin`/`HpPerLevelMax` e
  `SpPerLevelMin`/`SpPerLevelMax`.
- `PlayerData` ganhou `RandomHp` e `RandomSp`.

## #39 (`1793d24c`): write-behind

- `IItemRepository.DeleteItemAsync(Guid id)` passou a `DeleteItemAsync(ItemInstance item)`.
- `PlayerData` ganhou `Clone()`.

## #38 (`63df16d4`): visitantes da loja

- `IShop.Visitors` passou de `List<IPlayerEntity>` a `IReadOnlyCollection<IPlayerEntity>`.
- **Migração:** não lhe acrescentar nem remover entradas por fora da loja.

## #37 (`63164b93`): tempo e posse dos drops

- `IMap.AddGroundItem(...)` ganhou `TimeSpan? lifetime = null`. Recompilar. Quem implementa o `IMap`
  acrescenta o parâmetro.

## #32 (`d2e92cc8`) e #26 (`567e2294`): fases dos handlers

- São só acrescentos: `PacketPhaseAttribute(params EPhase[])` e, depois, a sua propriedade `IgnoredIn`.
- **Mudança de comportamento:** um handler de plugin sem `[PacketPhase]` herda as fases do handler que
  substitui. Se não substituir nenhum, só corre na fase `GAME`. Um handler para outra fase (login, seleção)
  tem de declarar o atributo.

## #27 (`1fa16f4a`): atraso para entrar em guilda

- Membro novo `IGuildManager.GetJoinPenaltyAsync(uint playerId, CancellationToken)`, que devolve
  `GuildJoinPenalty`.

## #23 (`294a5f8f`)

- Foi removido `IWorld.RemovePlayer(IPlayerEntity)`.
- **Migração:** `await world.DespawnPlayerAsync(player)`.

## #22 (`c0d83922`): apanhar itens só uma vez

- Membros novos `IGroundItem.TryClaim()` e `IGroundItem.ReleaseClaim()`.

## #21 (`c2102fde`): notícias da guilda

- `IGuildManager.DeleteNewsAsync(guildId, newsId, token)` ganhou `uint? authorId` antes do token.

## #19 (`812856d2`): IP do token

- Membro novo `IConnection.RemoteIpAddress`, do tipo `IPAddress`.

## #15 (`d9659bc7`): liderança da guilda

- `IGuildManager.SetLeaderAsync(uint playerId, bool toggle, ...)` passou a
  `Task<bool> SetLeaderAsync(uint guildId, uint playerId, bool toggle, ...)`.

## #13 (`3d660307`): token de sessão

- Membros novos `IGameConnection.SessionKey` (`uint`) e `IGameConnection.WarpPending` (`bool`).
- `TokenLogin` passou a implementar `ISensitivePacket`, e o `ToString` deixou de mostrar o utilizador e a chave.

## #10 (`b26b2942`): apagar itens por instância

- Foram removidos `IItemRepository.DeletePlayerItemAsync(uint playerId, uint itemId)` e a extensão com o mesmo
  nome.
- **Migração:** `DeleteItemAsync`, que desde o #39 recebe o `ItemInstance`.

## #9 (`e1a278b6`): regras da party

- O `IPartyManager` foi refeito. Saíram estes membros:
  - `CreateParty`;
  - `AddMember`;
  - `RemoveMember(uint)`;
  - `SetDistributeMode`;
  - `SetPendingInvite`;
  - `GetPendingInvite`;
  - `ClearPendingInvite`.
- Entraram:
  - `Join(leaderId, leaderName, guestId, guestName, out bool created)`;
  - `RemoveMember(PartyData, uint)`, que devolve `(Before, Disbanded)`;
  - `TryAddPendingInvite`;
  - `TakePendingInvite`;
  - `ClearPendingInvites`.
- **`PartyData`:**
  - perdeu o `Id`;
  - `LeaderId` passou a `init`;
  - `MemberIds` foi substituído por `Members`, do tipo `IReadOnlyList<PartyMember>`;
  - ganhou `MaxMembers = 8`.

## Item and yang movement log (S2-48)

Nothing that existed stops compiling: `MoveScope` and `MoveReason` (`QuantumCore.API.Core.Models`) are new. A plugin that
gives, takes or changes items or yang outside the server's own flows (shop, trade, quest, GM command, refine...) should
open `using var _ = MoveScope.Begin(MoveReason.X);` where the flow starts; without it the change is still written, but
with reason 0 (`Unspecified`) and a warning in the log. The commands of a plugin already run in a scope: `GmCommand`, or
`PlayerCommand` for those marked `[CommandNoPermission]`.

Additions of the same item, not breaking: `MoveReason.PlayerCommand`, `MoveScope.BeginWithLines` (a reason that is usually
written as a total, but with one line per change and the item id) and `ItemInstance.SplitFrom` (in memory only).
See `docs/design/item-history.md`.
