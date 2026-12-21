# Estado persistente das missões (QM-03)

Dono: `gameplay-engineer`. Base para o QM-04 (eventos), QM-05 (drops), QM-08 (timers) e QM-09 (flags do servidor).

## O que muda para o autor de uma missão

```csharp
[Quest("sino_01")]                       // id estável: é por ele que o progresso se grava, não pelo nome da classe
public sealed class RecemChegado(QuestState state, IPlayerEntity player) : Quest(state, player)
{
    ...
    State.SetName("cacar");              // o passo em que o jogador está
    var mortos = State.AddFlag("caes", 1);   // contador por nome; 0 é o mesmo que "não existe"
    State.GetFlag("caes");               // 0 se nunca foi posto
    State.TryTransition("cacar", "entregar");   // só passa se estiver em "cacar" agora

    // o passo, os itens, o yang e a experiência da recompensa: tudo ou nada, uma só vez
    var r = await CompleteAsync("entregar", "feito",
        new QuestReward(Gold: 1000, Experience: 1000, Items: [espada]));
}
```

- Não há nada a gravar: cada alteração ao `State` chega à base de dados pelo write-behind, sozinha, e volta no
  login. Uma missão continua a poder ser só uma classe com `Init()`.
- `[Quest]` sem id continua a funcionar, mas o estado só vive na sessão (as missões que já existem
  não mudaram: `InternalQuest`, `GrandMasterQuest`, `SashQuest`).
- Mudar o nome ou o espaço de nomes da classe não perde nada. Mudar o **id** perde, a não ser que o antigo fique em
  `[Quest("novo", Aliases = ["antigo"])]`: o jogador que só tem estado sob `antigo` herda-o e a primeira gravação
  passa-o para `novo`.
- Uma missão removida deixa as linhas na base: nada as apaga nem as lê; se voltar com o mesmo id, o progresso volta.

## Limites (a missão que os passa tem um erro: lança `QuestLimitException` ou `ArgumentException`)

| O quê | Limite |
|---|---|
| Id da missão, nome do estado, nome de uma flag | 1 a 32 caracteres de `a-z 0-9 _ .` |
| Flags por missão | 64 |
| Flags por jogador (todas as missões) | 256 |
| Valor de uma flag | `int`; `AddFlag` para nos limites do `int` em vez de dar a volta |

`TrySetFlag` devolve `false` em vez de lançar quando passa o número de flags. Na leitura, o que não cabe nos limites
(uma linha editada à mão, um limite baixado) fica de fora com um aviso: o login nunca falha por isso.

## Como se grava

- Tabelas `PlayerQuests` (jogador, id, estado) e `PlayerQuestFlags` (jogador, id, nome, valor), com migração em SQLite,
  MySQL e PostgreSQL. Apagar o personagem apaga-as (chave estrangeira em cascata).
- Uma gravação é o estado **inteiro** de uma missão de um jogador (`WriteBehindQueue.SaveQuestState`): junta-se por
  jogador e missão como as affects, o que sai do estado sai da base, e um estado vazio não deixa linhas. Corre no
  consumidor da fila, nunca no tick (o tick só põe uma cópia na fila).
- A recompensa usa `BeginUnit` do ADR-003: o novo estado, os itens, o yang e a experiência (o snapshot do jogador)
  entram na mesma transação, ou nenhum. Se a base recusar, é uma dead letter como a da loja: o jogador é desligado e o
  próximo login lê a base.
- Sessão do personagem (ADR-004): a gravação leva o número de sessão como as outras, por isso uma sessão antiga ou um
  personagem apagado são recusados sem escrever.

## A recompensa não se entrega duas vezes

1. `CompleteAsync` verifica o estado e passa-o a `to` **antes** do primeiro `await`. Duas respostas ao mesmo
   diálogo, ou dois diálogos, que cheguem enquanto a primeira espera pelo inventário ou pela cache, veem o estado
   novo e recebem `WrongState`. O jogador tem um só diálogo de cada vez (QM-02) e a segunda resposta ao mesmo
   `[NEXT]` já era ignorada; isto fecha o resto.
2. Os itens são marcados como retidos (como na loja) até a unidade ser decidida.
3. Se os itens não cabem, os que já entraram são retirados dentro da mesma unidade (a inserção e o apagar anulam-se
   na fila), o estado volta e devolve `NoSpace`. Yang a mais do que um jogador pode ter: `TooMuchGold`, sem tocar em nada.

## O motor atual serve? Sim; o que ficou e o que melhorou

Não refiz o motor. As missões são classes C# com `Init()`, o diálogo (`Text`, `NextAsync`, `ChoiceAsync`) e os eventos de
NPC por jogador estão certos para o que vem a seguir (QM-04 liga os eventos à mesma instância por jogador; QM-05 e
QM-08 só precisam de ler e escrever o `State`). O que lhe faltava era só o estado, que estava a meio caminho
(`QuestState` vazio, "todo load state").

Igual para o jogador: os diálogos, as respostas, o botão de continuar, a ordem dos eventos de NPC e o alcance
do NPC (QM-02). Melhor: cada missão tem o seu espaço de flags (duas missões não se pisam), o novo passo e a recompensa desse passo
gravam-se numa só transação (uma falha a meio não deixa o passo dado sem o prémio nem o prémio sem o passo), renomear a
classe não perde o progresso, e a recompensa não se duplica com duas respostas seguidas.

## Testes

- `Tests/Game.Tests/QuestStateTests.cs`: limites, nomes, zero remove, `TryTransition`, carregamento, ids e aliases,
  missão removida, missão sem id.
- `Tests/Game.Tests/QuestStatePersistenceTests.cs` (SQLite, MySQL e PostgreSQL; os dois últimos pedem Docker e correm no
  CI): ida e volta, substituir, apagar, aliases, unidade com item e yang recusada ou não, dead letter, personagem
  apagado, e o teste por propriedades (memória igual à base depois de operações ao acaso, também em unidades).
- `Tests/Game.Tests/ItemDropPersistenceTests.QuestReward.cs`: `CompleteAsync` no jogador a sério (sem espaço, yang a
  mais, estado errado, duas respostas, base recusa, relogin).
- `Tests/E2E/QuestStateTests.cs`: o bot faz 3 de 5, sai, volta com o contador certo, acaba, recebe a recompensa uma vez.
