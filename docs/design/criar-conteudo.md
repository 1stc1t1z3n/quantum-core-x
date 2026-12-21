# Criar conteúdo novo: guia e plano

Dono: `tech-lead`. Data: 21 dez. 2026, contra o `main` em `8ed1e68e`. Estado: **proposta**.
Nada disto está implementado, salvo o que a secção 1 diz que existe.

Cobre equipamentos, monstros, chefes, metins, mapas, NPCs, missões, habilidades e dungeons, só do lado do
servidor e dos dados.

**Decisões já tomadas:** sensação old school, textos em PT-PT, nível máximo 99. O conteúdo original fica como
está e o novo junta-se por cima. O ritmo de combate e de progressão não muda sem decisão do dono do projeto.

**Resumo:**

- Já se faz só com ficheiros: monstros e itens que reutilizem comportamentos existentes, drops, lojas, grupos,
  pontos de nascimento e mapas. Mas itens e monstros vivem num binário que não se revê num PR.
- Recomendação: **pacotes de conteúdo em JSON por cima dos dados base**, com herança, gamas de ids reservadas e
  um validador. Os drops, grupos, lojas e mapas mantêm os formatos de texto que o servidor já lê.
- O que falta para dungeons é um motor: instâncias de mapa, entrada, fases, portas, chefes com fases, prémios e
  limites diários.
- Primeira prova: "A Adega do Moinho", uma dungeon de duas salas num mapa existente (secção 6.3).

---

## 1. O que existe hoje

Caminhos a partir de `src/Libraries/Game.Server/`, salvo indicação.

### 1.1 Já dá só com ficheiros

| Conteúdo | Ficheiro na pasta de dados | Prova no código | Limites |
|---|---|---|---|
| Item (arma, armadura, material) | `item_proto` | `ItemManager.cs`, `LoadAsync` | Binário comprimido e cifrado. O repo só sabe ler |
| Monstro, NPC, metin | `mob_proto` | `MonsterManager.cs`, `LoadMobProtoAsync` | Igual. O `Folder` tem de apontar para uma pasta de animações existente, senão há aviso (`AnimationManager.cs`) |
| Drops | `common_drop_item.txt`, `etc_drop_item.txt`, `mob_drop_item.txt` | `Services/DropProvider.cs`, `Services/ParserService.cs` | Ver 1.3 |
| Pedras de alma dos metins | Configuração `Game:Drops:MetinStones` e `SpiritStones` | `DropProvider.DetermineDropMetinStone` | A lista tem de estar por ordem de id (pesquisa binária) |
| Grupos de monstros | `group.txt`, `group_group.txt` | `Services/SpawnGroupProvider.cs` | Ver 1.3 |
| Pontos de nascimento | `maps/<mapa>/regen.txt`, `npc.txt`, `stone.txt`, `boss.txt` | `Services/SpawnPointProvider.cs` | Ver 1.3 |
| Mapa | `atlasinfo.txt`, `maps/<mapa>/server_attr`, `Town.txt`, configuração `maps` | `Services/AtlasProvider.cs`, `Services/MapAttributeProvider.cs` | O repo lê o `server_attr` mas não o escreve (`Types/Lzo.cs` só descomprime) |
| Loja de NPC | `shops.tsv`, `shop_items.tsv` | `Shops/TsvShopProvider.cs`, `World/World.cs` (`LoadShops`) | O preço vem do item |
| Nome de NPC por língua | `locale/<língua>.json` | `Services/NpcTranslationManager.cs` | Só NPCs. Os outros nomes, o client mostra-os com os dados dele |
| Bónus aleatórios | `item_attr.txt`, `item_attr_rare.txt` | `PlayerUtils/ItemBonuses.cs` | — |
| Metin que chama monstros | Dois campos do `mob_proto` | `World/AI/StoneBehaviour.cs` | Ver 1.3 |

Um equipamento novo com bónus dos tipos já suportados funciona sem código (`PlayerUtils/ItemBonuses.cs`).

### 1.2 Exige código

| Conteúdo | Porquê | Prova |
|---|---|---|
| Missão | É uma classe C# com `[Quest]` | `Quest/QuestManager.cs`; estado em `docs/design/missoes/README.md` |
| Habilidade de jogador | O `skilltable.txt` muda números. O id vem de um enum e a lista por classe está no código | `Skills/PlayerSkills.cs` (`SkillList`), `UseSkillHandler.cs` |
| Item com uso próprio | Um ramo por tipo no handler | `PacketHandlers/Game/ItemUseHandler.cs` |
| IA diferente | `SimpleBehaviour` e `StoneBehaviour` são escolhidos no construtor pelo tipo | `World/Entities/MonsterEntity.cs`. O `Behaviour` já se pode trocar |
| Chefe com fases ou ataques especiais | Não há peça para isto. O mais parecido é a contagem de vida do metin | `World/AI/StoneBehaviour.cs`, `TookDamage` |
| Evento temporizado | Há `EventSystem`, sem formato de dados. A taxa de dano dos monstros já se muda por configuração | `src/Core/Core/Event/EventSystem.cs`; `Extensions/GameOptions.cs` (`MobDamageRate`) |

### 1.3 Falta, ou está errado, e atrapalha conteúdo novo

Lido no código, sem executar. Cada ponto precisa de um teste que falhe antes da correção.

| Falta | Prova |
|---|---|
| **Dungeons e instâncias.** Um mapa por nome e um por posição | `World/World.cs`: `_maps`, `_world`, `GetMapAt` |
| **Portais.** Os tipos `WARP` e `GOTO` nascem no mapa e não fazem nada | Só aparecem em `World/Map.cs` e `SyncPositionHandler.cs` |
| **Portas.** O tipo `DOOR` não tem comportamento e os atributos do mapa não mudam | `EEntityType.cs`; `World/Map.cs`, `IsAttr` |
| **Dano de habilidades.** O `Damage` só aceita golpes normais | `World/Entities/Entity.cs`, `Damage` (`NotImplementedException`); S2-11 |
| **Poções de cura.** O handler não tem ramo para elas | `ItemUseHandler.cs` |
| **Habilidades, regeneração, veneno e fúria dos monstros.** Os campos são lidos e nunca usados | `src/CorePluginAPI/Core/Models/MonsterData.cs`: `Skills`, `RegenPercentage`, `Enchantments`, `BerserkPoint`, `SummonId` |
| **Velocidade de ataque dos monstros.** Fixa em 2 s | `World/AI/SimpleBehaviour.cs` (`todo use attack speed`) |
| **Prémio por grupo.** XP e posse dos drops são de quem dá o último golpe | `Entity.cs`, `Damage`; `MonsterEntity.CalculateDrops`; BAL-05 |
| **Estado das missões.** O `main` cria um estado vazio em cada entrada | `QuestManager.InitializePlayer`; QM-03 em curso num branch |
| **Plugins.** Há interfaces, mas nada carrega um plugin | `src/CorePluginAPI/PluginTypes/`: `IServiceCollectionPlugin` e outras sem utilizadores |
| **Drop `Kill`.** O sorteio devolve quase sempre um índice fora da lista, o que lança a meio da morte. **Não usar até à correção** | `Drops/MonsterDropContainer.cs`, `GetOneIndex` |
| **Drop `Limit`.** O monstro do grupo é ignorado: cai de qualquer monstro para quem tenha o nível | `ParserService.ParseMobGroup`; `Extensions/DropExtensions.cs` |
| **Probabilidade em `group_group.txt`.** A comparação está ao contrário: 30 % faz nascer 70 % das vezes | `World/Map.cs`, `SpawnGroup`. O original sorteia de forma uniforme e ignora o peso (nota do balanço no BACKLOG): o CT-07 escolhe qual dos dois seguir |
| **Colunas do `regen.txt`.** Probabilidade, máximo e a marca de agressivo são lidos e ignorados | `World/SpawnPoint.cs`; `ParserService.GetSpawnFromLine` |
| **Grupos do metin.** Usa os campos de velocidade como gama de grupos (`short`) e deixa o último de fora | `StoneBehaviour.Init` |

O arranque também não protege os dados:

- Um carregador que falha só escreve um erro no log e o servidor continua (`GameServer.cs`, `ExecuteAsync`).
- Um monstro inexistente num `regen.txt` lança uma exceção que impede o arranque (`MonsterEntity`, construtor).
- Um grupo repetido substitui o anterior sem aviso, e dois mapas sobrepostos também (`World.LoadAsync`).
- Um drop de um item que não existe só avisa quando calha no sorteio (`DropProvider`).

---

## 2. Formato para conteúdo novo

### 2.1 Opções

| | A. Editar o binário | **B. Pacotes em JSON por cima da base** | C. Tabelas na base de dados |
|---|---|---|---|
| Revisão em PR | Não | **Sim** | Só com exportação |
| Original intacto | Não: mistura tudo | **Sim** | Sim |
| Validar sem servidor | Difícil | **Sim** | Precisa de BD |
| Código novo | Um escritor | **Fusão de JSON e validador** | Migrações nos três providers e um editor |
| Editar num backoffice | Não | Mais tarde, a gerar os mesmos ficheiros | Sim |
| Risco | Erro de um byte estraga tudo | Um passo de fusão no arranque | Produção diferente do repo |

**Recomendação: B.** O servidor já lê JSON com comentários (`Shops/JsonNpcShopProvider.cs`), por isso não há
dependências novas. As classes `ItemData` e `MonsterData` já existem: o JSON usa os nomes das propriedades delas.

Só os itens, monstros, textos e dungeons são JSON. Drops, grupos, lojas e mapas ficam nos formatos de hoje, lidos
também da pasta do pacote. Não vale a pena inventar um segundo formato para o que já funciona.

### 2.2 Um pacote

```
content/
  adega/
    pack.json              identificação, versão, dependências
    items.json
    monsters.json
    texts/pt-PT.json
    dungeons/adega.json
    mob_drop_item.txt      formatos que já existem
    group.txt
    shops.tsv, shop_items.tsv
    refine_proto.txt       melhoria de itens (S2-39)
    maps/<mapa>/...
```

`pack.json`:

```jsonc
{
  "id": "adega",
  "format": 1,                 // versão do formato; o servidor recusa uma que não conhece
  "version": "1.0.0",          // versão do conteúdo
  "requires": {                // o que usa dos dados base: o CI valida isto sem ter esses dados
    "items": [10], "monsters": [101], "maps": ["mapa_exemplo"]
  },
  "dependsOn": []              // outros pacotes
}
```

`monsters.json`, com herança:

```jsonc
[
  {
    "id": 45001, "base": 101,          // copia tudo do 101 e muda só o que está em "set"
    "set": { "Rank": 4, "Level": 18, "Hp": 9000, "DamageRange": [40, 60], "MinGold": 300, "MaxGold": 500 }
  },
  {
    "id": 46001, "base": 101,
    "set": { "Type": 2, "Level": 20, "Hp": 20000 },
    "stoneGroups": [40010, 40011]      // lista explícita, em vez da gama escondida nas velocidades
  }
]
```

`items.json`:

```jsonc
[
  { "id": 61000, "base": 10, "set": { "Limits": [{ "Type": 1, "Value": 15 }], "UpgradeId": 61001, "UpgradeSet": 40001 } },
  { "id": 61001, "base": 61000, "set": { "Values": [0, 0, 0, 22, 28, 3], "UpgradeId": 61002 } }
]
```

`texts/pt-PT.json`:

```json
{ "item.61000.name": "Espada do Moleiro+0", "monster.45001.name": "Rei da Adega", "dungeon.adega.enter": "A porta range." }
```

Regras:

1. **Herança de um nível de cada vez.** A base pode ser do original ou do pacote. Ciclos são erro.
2. Uma lista em `set` substitui a lista inteira. Não há fusão de listas.
3. Um id que já exista na base é erro. O pacote **não altera o original**.
4. Os drops de um pacote só valem para os monstros dele. Pôr um drop novo num monstro original muda o original e
   exige decisão do dono.
5. Um id publicado nunca se apaga nem muda de sentido: há itens nas mochilas. Retira-se com `"retired": true`, que
   deixa de o dar e mantém os dados.
6. O carregador constrói tudo de novo a cada leitura e só troca no fim. O `ItemManager.LoadAsync` corre duas vezes
   no arranque (também pelo `DropProvider`).
7. O número de versão do conteúdo sobe em cada publicação. O client precisa da mesma versão (2.4).

### 2.3 Gamas de ids

Os limites técnicos mandam:

- **Monstros até 65 535:** o pacote de nascimento leva o id em 16 bits (`MonsterEntity.ShowEntity`).
- **Equipamento visível até 65 535:** as partes do corpo vão em 16 bits (`CharacterInfo.Parts`, `CharacterUpdate.Parts`).
- **Outros itens:** 32 bits (`SetItem.ItemId`), sem esse problema.
- **Quantidade por pilha:** até 255 (`ItemInstance.Count`). O drop corta o resto sem avisar.

| Gama | Uso |
|---|---|
| Monstros 40000–44999 | Monstros comuns |
| Monstros 45000–45999 | Chefes |
| Monstros 46000–46999 | Metins |
| Monstros 47000–47999 | NPCs, portais e portas |
| Monstros 49000–49999 | Testes; nunca em produção |
| Itens 61000–64999 | Equipamento, em blocos de 10 (+0 a +9): 400 famílias |
| Itens 200000–298999 | Materiais, bilhetes, baús, consumíveis |
| Itens 299000–299999 | Testes |
| Grupos 40000–49999 | Grupos e grupos de grupos |
| Conjuntos de melhoria 40000–44999 | `UpgradeSet` (16 bits) |
| Mapas `qc_...` | Letras, números e `_`: o que o `atlasinfo.txt` aceita |
| Missões e dungeons | Texto de 1 a 32 caracteres `a-z 0-9 _ .`, a regra do QM-03 |

Cada pacote reserva um bloco e escreve-o no `pack.json`. O validador confirma que as gamas estão livres nos dados
base de cada servidor.

Mapas novos ocupam um lugar próprio nas coordenadas globais, junto aos que existem: a grelha cresce até à posição
mais distante (`World.LoadAsync`), e um mapa longe gasta memória à toa.

### 2.4 O client

O client precisa dos mesmos ids, nomes, tamanhos, limites e bónus. Para não haver duas verdades:

- o pacote é a fonte única;
- a ferramenta do validador gera um **export estável** em JSON, com `format`, a versão do conteúdo e só os campos
  que o client mostra. Os drops, as probabilidades e as fases das dungeons **não saem do servidor**;
- campos novos só se acrescentam; mudar o sentido de um campo sobe o `format`;
- a versão mínima do client (S2-26) sobe com o conteúdo, para ninguém entrar com dados antigos.

Os nomes cabem em 24 caracteres e na página de código 1252. O nome no pacote de personagem tem 25 bytes
(`CharacterInfo.Name`).

---

## 3. Validador e recarga

### 3.1 Uma biblioteca, três usos

| Onde | O que valida | Se falhar |
|---|---|---|
| CI | Os pacotes do repo, com um conjunto base de teste e a lista `requires` | O PR fica vermelho |
| Linha de comandos | Pacotes contra os dados completos do servidor | Código de saída 1 e a lista de erros |
| Arranque | O mesmo, em memória | **O servidor não arranca.** Desligar só o pacote deixava itens de jogadores sem dados |

O CI não tem os dados base. Por isso valida só o que o pacote declara em `requires`. A verificação completa corre
no arranque e antes de publicar. O pipeline só corre com alterações em `src/**`
(`.github/workflows/dotnet-pipeline.yml`): se os pacotes ficarem noutra pasta, muda-se o filtro.

### 3.2 Regras

**Erro** (bloqueia):

- id repetido, fora da gama ou já usado na base; herança em ciclo; `base` inexistente;
- campo desconhecido (apanha erros de escrita) ou valor que não cabe no tipo;
- referência partida: drop, grupo, membro, ponto de nascimento, loja, melhoria, porta, saída, NPC de entrada;
- cadeia +0 a +9 com falhas, com tamanhos diferentes ou que dê a volta;
- mapa sobreposto a outro, `server_attr` de tamanho errado, ponto de nascimento em terreno bloqueado;
- drop com probabilidade 0 ou acima do máximo, quantidade acima de 255;
- texto em falta em PT-PT, acima do limite ou fora da página 1252 (limites em `docs/design/missoes/guia-de-escrita.md`);
- fase de dungeon sem saída, porta que nunca abre, chefe que nunca nasce;
- gama de testes num servidor de produção.

**Aviso** (o autor justifica no PR):

- monstro ou item fora do orçamento (5.1);
- ganho por hora acima do teto da faixa;
- nível acima de 99;
- item que ninguém dá, monstro que não nasce, texto que ninguém usa;
- bónus acima dos tetos: elemento 20 (`Game:Battle:ElementApplyCap`), classe 30 % (BAL-15), faixa 20 %.

O relatório mostra também a **probabilidade real**. Num grupo `Drop`, "100" no ficheiro são 25 % por morte à mesma
diferença de nível: o valor × 10 000 compara-se com 4 000 000 (`DropProvider.CalculateDropPercentages`).

### 3.3 Recarga em desenvolvimento

É viável para itens, monstros, textos, drops, grupos e definições de dungeon. Comando de GM, **só em `Development`**:

1. ler e validar fora do tick;
2. se houver erros, mostrá-los e não mudar nada;
3. trocar as tabelas todas de uma vez dentro do tick (`SimulationThread.RunAsync`).

Um monstro vivo guarda os dados antigos até renascer (`MonsterEntity.Proto`). Uma dungeon a decorrer acaba com a
definição com que começou. As lojas são cópias feitas no arranque e têm de ser refeitas.

Continuam a pedir reinício: mapas novos, atributos de terreno, missões e comportamentos em C#.

Em produção não há recarga: o conteúdo muda com o servidor em baixo e com a versão do client. Não usar o
`SkillManager.ReloadAsync` como modelo: esvazia a tabela antes de ler a nova.

---

## 4. Dungeons

### 4.1 Peças

| Peça | Faz |
|---|---|
| **Modelo** | O mapa e a definição em JSON. Um por dungeon, carregado no arranque |
| **Instância** | Um `Map` privado do grupo, com as suas entidades, fase, portas e relógio |
| **Lugar** | Liga um jogador (id do personagem) a uma instância. Sobrevive à mudança de ligação |
| **Gestor** | Cria, atualiza e fecha instâncias. Vive no tick |

Estados: `reservada → aberta → fase 1..n → concluída → a fechar → fechada`.

### 4.2 Regras de jogo por omissão

| Ponto | Proposta |
|---|---|
| Entrada | O líder fala com o NPC. O servidor verifica **todos**: grupo, nível, bilhete, limite diário, distância ao NPC, vivos, sem troca nem loja aberta. Cada membro confirma |
| A solo | Permitido se a definição disser `minPlayers: 1` |
| Custo | O bilhete e a entrada do dia gastam-se juntos, numa unidade de escrita, antes do transporte |
| Limite diário | Conta à entrada. Recomeça às 06:00 de Lisboa, como as missões (QM-08) |
| Morte | Renasce no início da fase. A opção "cidade" sai da dungeon |
| Queda da ligação | O lugar fica guardado 3 minutos. Quem volta entra na mesma instância |
| Sair do grupo | Sai da dungeon |
| Tempo esgotado | Todos saem, sem prémio. O que já caiu ao chão foi de quem o apanhou |
| Fim | Prémio individual no baú, 60 s para sair, depois o servidor tira toda a gente |
| Queda do servidor | A instância perde-se. O jogador acorda na saída e recebe a entrada de volta |

### 4.3 Como encaixa no servidor

**Tick (ADR-001).** Uma só thread mexe nas instâncias. O gestor corre no `World.Update`, depois dos mapas: relógios,
condição da fase, criação e fecho. Nada de `await` nem I/O aí. A entrada precisa de gravar, por isso usa o padrão
das outras ações com escrita (`SimulationThread.RunAsync`) e **volta a verificar tudo** depois de cada espera.

**Mapas.** A instância partilha as coordenadas do modelo, porque o client conhece os mapas pela posição. Isto choca
com o que há hoje:

- `World.SpawnEntity` escolhe o mapa pela posição. Um monstro da instância nasceria no mapa público. O mapa de
  destino tem de ser explícito em todos os sítios que criam entidades: `Map`, `StoneBehaviour`, comandos de GM.
- O `Map` cria uma métrica por nome no construtor. Com instâncias acumulava métricas; passa a haver só uma, com o total.
- Cada `Map` lê os seus atributos do disco. As instâncias partilham os do modelo, que não mudam.
- Ao fechar, cancelam-se os eventos pendentes (drops, renascimentos). O `EventSystem` percorre todos em cada tick.

O resto já ajuda: ataque, alvo, itens no chão e NPCs procuram a entidade em `player.Map`, não pela posição.

**Transporte.** Mudar de mapa obriga o client a ligar outra vez (`PlayerEntity.WarpAsync`). O lugar fica na memória
do servidor, por id de personagem, e a entrada no mundo escolhe a instância. A decisão tem de ser tomada **ao
carregar o personagem**, porque nessa altura o client já escolhe o mapa a mostrar.

**Posição gravada.** Dentro de uma instância grava-se sempre a **saída**, nunca a posição real
(`PlayerEntity.SyncPosition` é o ponto único). Quem aparecer num mapa de dungeon sem lugar vai para a saída.

**Portas.** Uma porta fechada é um retângulo bloqueado da instância, consultado em `Map.IsAttr` e em
`IMovementTerrain.IsWalkable`. Vale para jogadores e monstros. O client recebe a porta como entidade e trava também,
mas quem manda é o servidor. **Falta confirmar como o client trata as portas.**

**Gravação (ADR-003).** O progresso da instância não se grava. Gravam-se, por jogador, a entrada do dia e o prémio,
com o estado das missões (QM-03): uma missão interna `dungeon` com flags por dungeon. Evita uma tabela nova.
O prémio é **uma unidade de escrita por jogador**. Uma unidade para o grupo inteiro perdia o prémio de todos se a
base de dados recusasse o de um.
Na mesma unidade da entrada grava-se uma marca de entrada em curso, apagada com o prémio ou com a saída; ao
carregar o personagem, uma marca sem lugar devolve a entrada e põe-no na saída.

**Mochila cheia.** O prémio fica marcado como por levantar e recolhe-se no NPC. Nunca se perde nem se dá duas vezes.

**Entre núcleos.** Na primeira versão a dungeon corre no mesmo núcleo que o mapa da entrada. O grupo só existe na
memória de um processo (`PartyManager`), por isso um grupo não atravessa núcleos. Mais tarde (DG-13): grupo
partilhado e lugar na cache comum, com validade curta e uso único.

**Desempenho.** Um limite de instâncias por núcleo, com mensagem quando está cheio. As entidades nascem em lotes
pequenos por tick. Monstros parados já dormem (S2-02). Meta: 30 instâncias com 60 monstros e 240 bots sem sair das
metas de tick do ROADMAP, e benchmarks sem regressão acima de 5 %.

### 4.4 Dados ou C#

| Em dados | Em C# |
|---|---|
| Entrada, limites, tempo, saída | O motor e cada verificação |
| Fases em sequência | Fases com ramos ou escolhas |
| Nascimento de grupos, portas, mensagens | Mecânicas próprias (puxar alavancas por ordem) |
| Condições: matar todos, matar um id, chegar a uma área, usar um item, esperar | Condições novas |
| Chefe: limiares de vida que chamam grupos ou mudam números | Ataques com desenho próprio |
| Tabela de prémios | A entrega |

**Sem linguagem de scripts.** Se uma dungeon precisar de "se" ou de ciclos, escreve-se uma classe C# com um id, como
as missões. Esse gancho só se cria quando a primeira dungeon o pedir.

### 4.5 Exemplo de definição

```jsonc
{
  "id": "adega", "map": "mapa_exemplo",
  "entry": { "npc": 47001, "minLevel": 15, "maxLevel": 25, "minPlayers": 1, "maxPlayers": 4,
             "ticket": { "item": 200001, "count": 1 }, "perDay": 2 },
  "start": { "x": 120, "y": 80 },
  "exit": { "map": "mapa_exemplo_2", "x": 300, "y": 410 },
  "timeLimitSeconds": 900, "reconnectSeconds": 180,
  "doors": [{ "id": "adega", "monster": 47002, "area": [140, 78, 146, 84] }],
  "phases": [
    { "id": "sala",
      "onStart": [{ "spawn": 40001, "x": 128, "y": 82, "count": 3 }, { "say": "dungeon.adega.enter" }],
      "until": { "killed": "all" },
      "onEnd": [{ "open": "adega" }] },
    { "id": "rei",
      "onStart": [{ "spawnMonster": 45001, "x": 160, "y": 81 }],
      "until": { "killed": 45001 },
      "onEnd": [{ "reward": "bau" }] }
  ],
  "bosses": { "45001": [{ "belowHpPercent": 50, "spawn": 40002, "say": "dungeon.adega.rage" }] },
  "rewards": { "bau": [{ "item": 200010, "count": 2 }, { "item": 61000, "count": 1, "chancePercent": 5 }] }
}
```

Um limiar do chefe dispara uma só vez, mesmo que um golpe salte vários. O prémio vai a cada membro presente que
tenha participado, com sorteio individual.

---

## 5. Receitas

### 5.1 Orçamento de balanço

Números **propostos**, para o `balance-designer` validar com simulação e o dono aprovar. Partem do estudo em
`docs/design/game-loop-e-balanceamento.md`.

| Medida | Alvo |
|---|---|
| Valores de uma peça | Entre −5 % e +5 % da peça original do mesmo nível, casa e melhoria |
| Bónus fixos | A soma não passa a da peça de referência. Sobe um, desce outro |
| Tempo para matar, um jogador do mesmo nível | Comum 3–5 s; forte 8–12 s; metin 60–120 s |
| Tempo para matar um chefe de dungeon | 90–180 s com o grupo mínimo |
| Dano recebido | Um golpe normal de chefe tira até 15 % da vida; um ataque anunciado, até 40 % |
| XP e yang por hora numa dungeon | Até 1,25 × a caça da mesma faixa, com a espera e o prémio incluídos |
| Drop raro | Diz-se em horas esperadas até cair, não só em percentagem |

Como calcular:

- vida do monstro = tempo-alvo × dano por segundo medido do jogador de referência;
- valor dos drops = Σ (probabilidade real × preço de venda), por morte e por hora;
- o yang por hora de cada faixa está na secção 3.1 do estudo (por exemplo, cerca de 135 000 no 71–80).

Enquanto as habilidades não derem dano e as poções não curarem (1.3), o balanço mede-se só com golpes normais e
**tem de ser refeito** quando isso entrar.

### 5.2 Equipamento novo

| Passo | Quem | Sai |
|---|---|---|
| 1. Ficha: para quem, nível, de onde vem, o que troca | `game-designer` | Ficha curta |
| 2. Valores do +0 ao +9 e custo de melhoria | `balance-designer` | Tabela com a peça de referência |
| 3. Pacote: 10 itens, textos, melhoria, origem | `gameplay-engineer` | PR `feat/...` |
| 4. Testes | `qa-automation` | Ver abaixo |
| 5. Export e aspeto | `client-engineer` e `art-director` | Peça visível no client |
| 6. Revisão | `code-reviewer`, `security-engineer` | Aprovação |

Testes headless: receber, vestir, bónus certos, despir volta ao valor anterior, recusar nível ou classe errados,
melhorar +0 → +1, vender, relogar.

- [ ] Bloco de 10 ids reservado, cadeia sem falhas
- [ ] Valores dentro do orçamento, ou justificados
- [ ] Tem uma origem e um preço de venda
- [ ] Nomes em PT-PT até 24 caracteres
- [ ] Os bónus usam tipos que já contam no servidor

### 5.3 Monstro novo

| Passo | Quem | Sai |
|---|---|---|
| 1. Papel no mapa e comportamento | `game-designer` | Ficha: agressivo, medroso, corpo a corpo ou à distância |
| 2. Vida, dano, defesa, XP, yang, drops | `balance-designer` | Tabela e simulação |
| 3. Pacote: monstro com `base`, grupo, nascimento, drops, textos | `gameplay-engineer` | PR |
| 4. Testes | `qa-automation` | Ver abaixo |
| 5. Aspeto | `art-director` | Até existir, usa a aparência da base |

Testes headless: nasce, é agressivo à distância certa, morre dentro do tempo-alvo com a semente fixa, dá XP e
yang, larga o item com drop forçado, renasce.

- [ ] A pasta de animações existe (herdada ou nova): sem ela o movimento no servidor fica errado
- [ ] O tempo para matar está medido, não estimado
- [ ] O grupo e o ponto de nascimento não caem em terreno bloqueado
- [ ] Não usa campos que o servidor ignora (1.3)

### 5.4 Chefe

O mesmo que um monstro, mais:

- 2 ou 3 fases no máximo, cada uma com uma coisa nova que se percebe sem ler;
- cada ataque forte é anunciado antes;
- o que acontece se fugirem todos: volta ao sítio e recupera a vida. **Falta:** hoje nenhum monstro regenera (CT-10);
  até lá o chefe volta com a vida cheia, reposta no regresso ao sítio (DG-06);
- quem tem direito ao prémio: na dungeon, cada membro; em mapa aberto, ver BAL-05.

Testes: cada limiar dispara uma vez, mesmo com um golpe enorme; o relógio de fúria; morte a meio de uma fase;
os ajudantes desaparecem com o chefe.

- [ ] Simulado com 1, com o mínimo e com o máximo de jogadores
- [ ] Nenhum sítio do mapa onde se bate nele sem levar

### 5.5 Metin

O mesmo que um monstro com `Type` pedra, mais:

- `stoneGroups` com os grupos que chama. Cada limiar (10 % da vida) faz nascer **todos** os grupos da lista: contar
  o total antes de escolher;
- pedra de alma: entrada em `Game:Drops:MetinStones`, por ordem de id. As probabilidades do grau somam 100;
- nascimento em `stone.txt`, com intervalo.

Testes: até 10 vagas ao todo, sem repetir nenhuma; os monstros chamados morrem com a pedra; a pedra de alma cai com sorteio
forçado; dois jogadores ao mesmo tempo.

- [ ] Total de monstros vivos por pedra abaixo do limite acordado
- [ ] Não há mais do que uma pedra por zona de caça pequena

### 5.6 Dungeon completa

| Passo | Quem | Sai |
|---|---|---|
| 1. Spec: tema, mapa, salas, duração, porquê repetir | `game-designer` | `docs/design/dungeons/<id>.md` |
| 2. Falas e missão de acesso, se houver | `quest-designer` | Textos PT-PT |
| 3. Orçamento: ganho por hora, limite diário, bilhete | `balance-designer` | Tabela e simulação |
| 4. Monstros, chefe e prémio | Receitas 5.2 a 5.4 | Pacote |
| 5. Definição em JSON | `gameplay-engineer` | PR |
| 6. Cenário E2E | `qa-automation` | Ver abaixo |
| 7. Carga | `qa-performance` | Números no PR |
| 8. Revisão de abusos | `security-engineer` | Lista de tentativas |
| 9. Jogar no client, com grupo cheio | Dono do projeto | Aprovação do ritmo |

Testes headless:

- [ ] Dois bots entram, limpam a sala, a porta abre, matam o chefe, cada um recebe o seu prémio, saem
- [ ] Dois grupos ao mesmo tempo não se veem
- [ ] Recusas: nível, limite diário, sem bilhete, membro longe, membro em troca; nada é cobrado
- [ ] Desligar e voltar em menos de 3 minutos; e depois dos 3 minutos
- [ ] Tempo esgotado a meio do chefe
- [ ] Matar o servidor a meio: todos acordam na saída, com a entrada devolvida
- [ ] Mochila cheia: o prémio fica por levantar e só se levanta uma vez
- [ ] Depois de fechar: zero entidades, zero eventos pendentes, zero lugares

### 5.7 Mapa, NPC, missão e habilidade

- **Mapa:** posição no atlas, atributos, cidade, nascimentos. Precisa de uma ferramenta que escreva o `server_attr`
  a partir de um formato aberto (CT-12), para o servidor e o client usarem a mesma fonte.
- **NPC:** monstro com `Type` NPC, `npc.txt`, nome em `locale/`, loja ou missão. Já funciona com ficheiros.
- **Missão:** segue `docs/design/missoes/guia-de-escrita.md`. É código C# com textos à parte (QM-10).
- **Habilidade:** não há conteúdo novo possível antes de as atuais darem dano (S2-11). O id viaja em 8 bits e as
  listas por classe são fixas. Mudar habilidades mexe no ritmo de combate: exige decisão do dono.

### 5.8 Pronto quer dizer

- [ ] Validador sem erros, contra os dados completos
- [ ] Build sem avisos e testes verdes, com o cenário E2E do conteúdo
- [ ] Números de balanço no PR, com o comando que os produziu
- [ ] Textos PT-PT revistos
- [ ] Export do client gerado, com a mesma versão
- [ ] Aprovado pelo `code-reviewer`; e pelo `security-engineer`, se der itens ou yang
- [ ] Jogado uma vez no client

---

## 6. Plano

Os ids são sugestões: o `producer` dá os definitivos. Tamanhos do BACKLOG: S, M, L.

### 6.1 Fase 1: dados

| ID | Título | Dono | Tam. | Depende de | Critério de aceitação |
|---|---|---|---|---|---|
| CT-01 | ADR do formato de conteúdo: pacotes, herança, gamas, versão | tech-lead | S | Decisões da secção 7 | ADR aceite, com as opções da 2.1 |
| CT-02 | Carregador de pacotes: itens e monstros com herança; drops, grupos, lojas e nascimentos lidos do pacote | gameplay-engineer | M | CT-01 | Um item e um monstro de teste herdados funcionam num E2E; sem pacotes, os dados carregados são iguais aos de hoje |
| CT-03 | Validador: biblioteca, linha de comandos e passo no CI | gameplay-engineer (com devops-sre) | M | CT-02 | Um teste por regra de erro da 3.2; um pacote partido deixa o CI vermelho com o ficheiro e o id |
| CT-04 | Arranque seguro: erro de conteúdo impede o arranque com uma mensagem clara; a base mantém o comportamento atual | server-core-engineer | S | CT-03 | Teste: id em falta num ponto de nascimento dá o ficheiro e a linha, não uma exceção solta |
| CT-05 | Textos do pacote e export para o client, com `format` e versão | gameplay-engineer (com protocol-engineer) | S | CT-02 | Export igual byte a byte em duas corridas; sem drops nem fases; falta de texto é erro |
| CT-06 | `/reload_content`, só em `Development` | gameplay-engineer | S | CT-03 | Muda a vida de um monstro sem reiniciar; com erro não muda nada; em produção o comando não existe |
| CT-07 | Corrigir os leitores: `Kill`, `Limit`, probabilidade de `group_group.txt`, máximo e probabilidade do nascimento, grupos do metin | gameplay-engineer | M | — | Um teste por ponto, a falhar antes; os números que mudam no jogo original vão ao dono antes do merge |
| CT-08 | Poções de cura | gameplay-engineer | S | — | E2E: beber cura o valor certo e gasta uma; sem dupe com a base a recusar |
| CT-09 | Portais e áreas de transporte | gameplay-engineer | M | — | E2E: pisar o portal muda de mapa; longe não muda; sem repetição em ciclo |
| CT-10 | Monstros: regeneração, velocidade de ataque, habilidades e estados que os dados já têm | gameplay-engineer (com balance-designer) | L | S2-11 | Um teste por campo; **muda o combate original: decisão do dono antes** |
| CT-11 | Simulador de orçamento: tempo para matar, ganho por hora, valor dos drops | balance-designer | M | CT-02 | Corre sobre um pacote e escreve a tabela da 5.1; os alvos aprovados ficam no validador como avisos |
| CT-12 | Escrever o `server_attr` a partir de um formato aberto | server-core-engineer | M | — | Ida e volta igual célula a célula num mapa de teste |

### 6.2 Fase 2: dungeons

| ID | Título | Dono | Tam. | Depende de | Critério de aceitação |
|---|---|---|---|---|---|
| DG-01 | ADR das instâncias: posição, lugar, gravação, núcleos | tech-lead | S | — | ADR aceite, com a secção 4.3 |
| DG-02 | Instâncias de mapa: destino explícito ao criar entidades, atributos partilhados, métrica única, fecho limpo | server-core-engineer | M | DG-01 | Duas instâncias do mesmo mapa não se veem; fechar deixa zero entidades e eventos; benchmark sem regressão acima de 5 % |
| DG-03 | Entrada e saída: NPC, verificações, confirmação do grupo, bilhete, transporte | gameplay-engineer | M | DG-02, QM-03 | E2E de entrada; cada recusa testada sem cobrar |
| DG-04 | Lugar, posição gravada, queda da ligação e do servidor | persistence-engineer (com gameplay-engineer) | M | DG-03 | E2E: voltar em 3 minutos, voltar tarde e matar o servidor |
| DG-05 | Motor de fases, relógios e portas, a partir do JSON | gameplay-engineer | M | DG-02, CT-03 | Uma definição de teste com cada ação e condição; a porta fechada trava jogadores e monstros |
| DG-06 | Chefe com limiares e regresso ao sítio | gameplay-engineer | M | DG-05 | Cada limiar uma só vez; ajudantes limpos |
| DG-07 | Limite diário e prémio individual, com levantamento posterior | gameplay-engineer (com persistence-engineer) | M | DG-03, QM-03, QM-08 | Teste por propriedades: nunca duplica nem perde; o dia muda às 06:00 com relógio falso |
| DG-08 | Client headless: diálogos, mudança de mapa e baú; cenário completo | protocol-engineer (com qa-automation) | M | DG-05, QM-11 | A lista da 5.6 corre verde |
| DG-09 | Carga com instâncias | qa-performance | S | DG-05 | 30 instâncias com 240 bots dentro das metas de tick; memória estável depois de 500 aberturas e fechos |
| DG-10 | Revisão de abusos | security-engineer | S | DG-07 | Lista de tentativas com testes: entrar sem lugar, repetir prémio, atravessar porta |
| DG-13 | Dungeon noutro núcleo: grupo partilhado e lugar na cache | server-core-engineer | L | DG-04 | E2E com dois núcleos. **Só se um núcleo não chegar** |

### 6.3 Primeira prova: "A Adega do Moinho"

Uma dungeon pequena, de ponta a ponta, com **um** monstro e **um** equipamento novos.

| | |
|---|---|
| Nível e grupo | 15 a 25, de 1 a 4 jogadores, 8 a 12 minutos |
| Mapa | Um interior pequeno que já exista, só como modelo: cada grupo tem a sua cópia. Sem terreno novo |
| Sala 1 | Três grupos de monstros originais. A porta abre quando morrem todos |
| Sala 2 | **Rei da Adega** (monstro novo, com `base`), que aos 50 % chama um grupo |
| Prémio | Materiais existentes e 5 % de **Espada do Moleiro** (nova, +0 a +9) |
| Entrada | Bilhete barato no NPC, 2 vezes por dia |

Porquê esta: nível baixo joga-se com golpes normais, por isso não espera pelo dano das habilidades nem pela arte
nova. O monstro usa a aparência da base até haver modelo. Exercita o motor inteiro: instância, fase, porta, chefe,
prémio, limite, queda.

| ID | Título | Dono | Tam. | Depende de | Critério de aceitação |
|---|---|---|---|---|---|
| DG-11 | Spec, falas e balanço da Adega | game-designer (com quest-designer e balance-designer) | S | CT-11 | Spec com números e o mapa escolhido, aprovada pelo dono |
| DG-12 | Pacote da Adega | gameplay-engineer | M | CT-01 a CT-05, CT-07, CT-08, DG-01 a DG-11 | A lista da 5.6 verde e a 5.8 completa; jogada pelo dono |

Depois dela: uma dungeon à volta do nível 75, que é onde falta conteúdo (BAL-12). Essa já precisa das habilidades.

### 6.4 Ordem

```
CT-07, CT-08            independentes: já em curso, fora deste plano
CT-01 → CT-02 → CT-03 → CT-04, CT-05, CT-06, CT-11
DG-01 → DG-02 → DG-03 → DG-04, DG-07
              → DG-05 → DG-06, DG-08, DG-09
tudo isto → DG-10, DG-11 → DG-12
fora da prova: CT-06, CT-09, CT-10, CT-12, DG-13
```

De fora do plano mas necessários: QM-03 (em curso), QM-08 e QM-11. A melhoria de itens (S2-39) já está no `main` (PR #237): a
espada nova usa os conjuntos de `refine_proto.txt`.

São **25 tarefas** (9 S, 14 M, 2 L). A primeira prova precisa de **20** (8 S, 12 M).

---

## 7. Decisões do dono

| # | Decisão | Proposta |
|---|---|---|
| 1 | Onde ficam os pacotes reais: neste repo, com prémios e probabilidades à vista de todos, ou à parte | Exemplos e testes aqui; o conteúdo real à parte |
| 2 | Teto de ganho de uma dungeon face à caça | 1,25 × |
| 3 | A entrada do dia conta à entrada ou ao acabar | À entrada, devolvida se o servidor cair |
| 4 | Entrar a solo | Sim na Adega; decidir dungeon a dungeon |
| 5 | Corrigir os leitores de drops e grupos muda o que hoje cai e nasce | Corrigir, com os números à vista antes do merge |
| 6 | Ligar regeneração, habilidades e estados dos monstros originais | Sim, mas num item à parte e testado no jogo |
| 7 | Drops novos em monstros originais | Não, salvo decisão caso a caso |
| 8 | Prémios trocáveis ou presos ao jogador | Trocáveis, com o limite diário a travar o abuso |

## 8. Por confirmar

- Os pontos da 1.3 foram lidos, não executados.
- Como o client trata as portas e um mapa reutilizado como dungeon.
- Se as gamas da 2.3 estão livres nos dados de cada servidor.
- O custo real de 30 instâncias: só o DG-09 o diz.
- Os números da 5.1: são ponto de partida, sem simulação feita.
