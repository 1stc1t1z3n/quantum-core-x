# ADR-004 — Sessão do personagem e gravação ao sair

Estado: **aceite** (dezembro 2026; PRs #208 e #210 a #214). Continua o [ADR-003](ADR-003-write-behind.md): a fila de escrita
e o número de sessão estão descritos lá (pontos 4 a 6 e 12) e não se repetem aqui.

## Contexto

Um personagem tem de estar, a cada momento, numa só sessão que o altera, e tudo o que essa sessão ganha ou perde tem de
estar na base de dados antes de outra a ler. A base de dados é a fonte de verdade; a memória do core e a cache podem
estar atrás ou à frente dela. Cada decisão abaixo fecha uma maneira de duas sessões, ou de uma sessão e uma gravação
atrasada, se cruzarem.

## Decisão

1. **Uma ligação de jogo por conta.** Um login (`TokenLoginHandler`) fecha as outras ligações da conta e espera que
   terminem (até 10 s) antes de carregar os personagens; se uma não termina, o login é recusado.
   - Porquê: o que a ligação antiga grava ao sair já está na BD quando a nova lê. Só abrange as ligações deste core;
     entre cores vale a chave de sessão atual da conta.
   - Alternativa recusada: deixar as duas viver e resolver depois, que obriga a reconciliar dois estados em memória.

2. **O fecho grava uma vez.** `Connection.Close` corre o `OnCloseAsync` uma só vez, por qualquer caminho (cliente,
   handler, comando, shutdown), e a saída do mundo (`World.DespawnPlayerAsync`) é uma só por jogador: quem a pede
   outra vez recebe a mesma `Task`. Se o jogador está no mundo, grava numa unidade as skills, os affects e a linha do
   jogador (com o tempo de jogo) e espera pelo commit; os itens já estavam na fila, à frente. A barra rápida vai a
   seguir, à parte. No fim liberta a conta, mesmo que a gravação tenha falhado; depois de um `Warp` enviado, a chave
   da conta fica 30 s à espera do core de destino.
   - Porquê: duas gravações de saída corriam uma contra a outra e contra o tick.
   - Alternativa recusada: gravar em cada sítio que fecha a ligação.

3. **O warp grava antes de o client receber o `Warp`.** O jogador sai do mundo com o destino como posição, e só quando
   o personagem está no commit e a fila gravou o que tinha pendente é que se emite a chave de sessão e se envia o
   pacote. Se a gravação do personagem falha ou a ligação fecha, não há `Warp`, a chave não fica válida e a sessão
   acaba. A barra rápida é a exceção: se só ela for recusada, fica no log e o warp continua.
   - Porquê: o client volta a ligar logo e o core de destino lê o jogador da BD.
   - Alternativa recusada: enviar o `Warp` e gravar em paralelo (o destino leria o estado antigo).

4. **Uma só fila para o estado de jogo do personagem.** Jogador, itens, affects, skills e barra rápida passam pela
   `WriteBehindQueue` (um consumidor, lotes por ordem de chegada); a barra já não usa a cache nem um contexto próprio.
   A guilda do personagem e as datas em que saiu dela ou a desfez gravam-se diretamente, fora da fila.
   - Porquê: uma só ordem de commit, por isso a BD nunca tem uma alteração sem as anteriores, salvo as que foram
     recusadas (dead letter).
   - Alternativa recusada: cada repositório a gravar com o seu `DbContext`, sem ordem entre eles.

5. **Número de sessão por personagem** (ADR-003, ponto 12). Só a seleção o sobe; quem verifica é a fila: a fila só grava
   na BD o que vem da última sessão. Uma seleção de cada vez por personagem neste core, e uma ligação já fechada não tira número.
   - Porquê: a regra vale com um core ou vários e não depende da cache.
   - Alternativa recusada: um bloqueio na cache por personagem (a cache pode ser apagada) ou uma versão por linha.

6. **Apagar um personagem é recusado enquanto houver sessão dele neste core.** A sessão conta desde que a entidade é criada até ao
   fim do seu scope; o client recebe só o `DeleteCharacterFail`. Um personagem sem linha conta como sessão antiga: o que um
   core ainda tem dele é recusado e a sessão sai.
   - Porquê: apagar a meio deitaria fora uma sessão viva.
   - Alternativa recusada: apagar e deixar a sessão falhar.

7. **Uma entidade que nunca entra no mundo é libertada.** O mapa só liberta quem lá esteve. Por isso a ligação que
   fecha liberta a entidade sem `SpawnedOn` (sem gravar, a BD já está como deve), a seleção cuja ligação fechou entretanto
   liberta a que criou, e a `PlayerFactory` liberta a que falhou a carregar.
   - Porquê: a entidade guarda o scope, o lugar na fila e as subscrições, e é ela que impede apagar o personagem.
   - Alternativa recusada: deixar ao `Dispose` do scope da ligação.

8. **A doação de experiência à guilda grava primeiro o jogador.** O jogador é gravado pela fila (uma sessão que não é
   a atual é recusada e a guilda não recebe nada); depois a guilda toma a experiência numa transação que lê a guilda
   com o nível e a experiência atuais. O que a guilda não tomou é devolvido e gravado. Se o resultado do commit da guilda
   não se conhece (`WriteOutcomeUnknownException`), não se devolve.
   - Porquê: um crash entre os dois passos perde a doação, nunca cria experiência.
   - Alternativa recusada: guilda primeiro (um crash a seguir duplicava experiência), ou uma só transação, que
     deixaria a gravação do jogador fora da fila e da verificação de sessão.

## Atualização

Os cores param todos e atualizam todos ao mesmo tempo. Não se arranca um core novo ao lado de um antigo: um core
antigo não sobe nem leva o número de sessão e as suas gravações não são verificadas. As alterações à API dos plugins
estão em `docs/plugins/QUEBRAS-API.md`.

## Consequências

- Cada gravação de lote faz um `UPDATE` e um `SELECT` a mais (medido no ADR-003, ponto 12).
- Uma gravação de uma sessão que já não é a atual não deixa rasto na BD e acaba a sessão sem gravar.
- Os testes estão em `Tests/E2E` e `Tests/Game.Tests` (`SingleSessionTests`, `WarpSaveTests`, `CloseSaveTests`,
  `SessionNumberTests`, `DeleteCharacterTests`, `GuildDonationTests`). Sem teste próprio: o login recusado porque a
  ligação antiga não terminou em 10 s, e os casos declarados no PR #214.
