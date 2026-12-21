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
        new QuestReward(Gold: 1000, Experience: 1000, Items: [new QuestRewardItem(espadaVnum)]));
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
## A recompensa: um só passo, sem `await` a meio

`CompleteAsync` faz tudo o que decide e tudo o que muda num só passo síncrono, como o fim de uma troca:

1. Recusa antes de tocar em nada: o jogador não pode receber (morto, a sair, em warp, sessão antiga ou fila parada:
   `Unavailable`), já há outra recompensa à espera da base (`Busy`, por isso um passo encadeado espera pela sua vez),
   a missão não está em `from` (`WrongState`), o yang passava o máximo (`TooMuchGold`) ou algum item não cabe na mochila
   (`NoSpace`, medido a colocar em memória, o maior primeiro, e a tirar tudo se falhar). Nada foi tocado: não há nada
   a desfazer.
2. Só então muda o estado, entram os itens, soma o yang e a experiência e põe **uma** unidade na fila (estado, itens,
   linha do jogador). Duas respostas ao mesmo diálogo veem o estado novo: uma só recebe `Granted`.
3. Espera pelo commit com os itens retidos (não se largam, vendem, dão nem usam). Só depois o client vê os itens e os
   pontos. Se a base recusar, é a dead letter normal (a sessão acaba, o client não viu nada) e `CompleteAsync` lança
   `DeadLetterException`.
4. A recompensa descreve os itens (`QuestRewardItem(vnum, quantidade)`) e as instâncias criam-se em cada chamada: a
   mesma `QuestReward` serve para vários jogadores e várias vezes. Sockets e bónus não fazem parte (nenhuma missão
   precisa deles ainda).
5. Uma troca aberta não impede: a troca volta a verificar a mochila ao ser aceite. O experiência passa por `AddPoint`, que
   pode mostrar a subida de nível antes do commit; se a base recusar, a sessão acaba e o login seguinte tem o nível antigo.

`AddFlag` copia as flags da missão (no máximo 64 pares) em cada alteração para a fila. Adiar a cópia para uma vez por
tick pedia uma lista suja por jogador e um gancho no tick; o custo é do tamanho do `AffectData`. Fica assim até o QM-04
(eventos de `kill`) mostrar que pesa.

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
