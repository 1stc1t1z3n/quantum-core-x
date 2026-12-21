# ADR-007 — API de gestão do servidor

Estado: **proposto** (dezembro 2026). Dá ao backoffice e ao site uma porta interna para ler o estado do servidor e pedir um
número fechado de ações. Assenta no [ADR-001](ADR-001-modelo-de-execucao.md) (o mundo só muda no tick), no
[ADR-003](ADR-003-write-behind.md) e [ADR-004](ADR-004-sessao-e-gravacao.md) (gravar fora do tick, "feito" só depois do commit) e
no [ADR-006](ADR-006-manifesto-assinado.md) (assinatura ECDSA P-256 com rótulo próprio). Contas e sanções (S2-49, S2-50) já
existem; o histórico de itens (S2-48) entra quando estiver no `main`.

## Decisão

### 1. Onde vive e quem lá chega

- Cada processo expõe **a sua parte**, com o mesmo formato, sob `/gestao/v1`: o de login (contas, sanções, palavras-passe) e o do
  jogo (estado, personagens, itens, expulsar, aviso). O cliente da web junta os dois endereços. Num só processo (`Single`) são
  os dois no mesmo endereço.
- Um servidor HTTP interno (Kestrel) arrancado pelo próprio serviço, **desligado se `Management:Address` não estiver
  configurado**. `http` só em `127.0.0.1`/`::1`; qualquer outro endereço exige `https` com certificado configurado, senão o
  serviço recusa arrancar. Sem Redis pelo meio, sem redirecionamentos, sem CORS.
- **Três credenciais**, uma por âmbito: `site`, `leitura`, `comandos` (`Management:Credentials:Site|Read|Command`, ou `...File`),
  no padrão do `ServiceCredential`: de 32 a 256 carateres, comparadas em tempo constante, **duas válidas por âmbito** para trocar
  sem parar (`Site`/`SiteNext`). O mesmo valor em dois âmbitos recusa o arranque. Credencial certa no âmbito errado: 403.
  Sem credencial ou errada: 401.
- Limites: corpo máximo (16 KiB nos comandos, 1 KiB no resto, 4 KiB nas palavras-passe), resposta máxima 1 MiB, pedidos por
  minuto **por âmbito** (as duas credenciais de um âmbito partilham o contador; o do site é mais alto), uma ligação lenta não prende o serviço (tempos limite de cabeçalhos e de corpo).

### 2. Leitura

Lê da base de dados ou de cópias que o tick publica (um instantâneo imutável trocado por referência); **nunca espera pelo tick nem
toca no mundo**. Nunca devolve hash de palavra-passe, código de apagar personagem, IP nem, sem ser no pedido separado de dados
pessoais, o email. Pesquisa e paginação no servidor, com tamanho de página limitado; texto que pareça um email é recusado.

### 3. Palavra-passe para o site

`POST /contas/verificar` (âmbito `site`) usa **os mesmos contadores** do login (`LoginFailures`, por conta e por endereço, em IPv6
por /64), com o endereço do jogador que o Site manda (só se acredita nele porque vem com a credencial do Site). Responde
`certa`, `errada` ou `tentativas-a-mais`, igual para nomes que não existem (também se contam), e calcula sempre o hash, no máximo
num quarto dos núcleos ao mesmo tempo (acima disso, 429). O endereço tem de poder ser de um jogador: o da própria máquina é recusado.

### 4. Comandos (segunda parte)

`POST /gestao/v1/comandos`, corpo JSON e assinatura em `X-Qcx-Signature` (ECDSA P-256, r ‖ s, sobre SHA-256 de
`"QCX-COMMAND-1" ‖ 0x00 ‖ bytes exatos do corpo`). O servidor verifica **antes de ler**, aceita duas chaves públicas, recusa campos
desconhecidos ou repetidos. Confere: validade pelo **seu** relógio (no máximo 5 minutos no futuro), reino e canal (o destinatário),
lista fechada de tipos (`kick-character`, `send-notice`, `sanction-account`, `lift-sanction`), a permissão que cada tipo pede,
limites por autor e por tipo por hora, e recusa agir sobre contas com permissões de GM (a regra do `RankedSanctions`).

- **Idempotência e reinício:** o `id`, o estado e o efeito gravam-se na **mesma unidade** da fila de escrita (`BeginUnit`), numa
  tabela `management_commands` da base do jogo (guardada 90 dias, com a sequência e o hash da auditoria). O mesmo `id` com o mesmo
  conteúdo devolve o recibo; com outro conteúdo, recusa. Um comando aceite que não chegou ao commit antes de uma queda fica
  **recusado** no arranque, nunca aplicado depois. `WriteOutcomeUnknownException` deixa o recibo em `aceite` até se confirmar.
- **Sanções, em duas bases:** o recibo é da base do jogo e a sanção da do login, por isso não cabem numa unidade. O `id` do
  comando vai até à sanção, numa coluna única, e `ISanctionService` é idempotente por ele. No arranque, um comando de sanção que
  ficou em `aceite` resolve-se **perguntando ao login por esse `id`**, nunca recusando às cegas.
- **Aviso:** não tem efeito na base. Se o servidor cair entre mostrá-lo e gravar o recibo, o recibo fica recusado com o aviso já
  mostrado; aceita-se.
- **Execução:** o handler HTTP só põe o comando numa **fila limitada**; o tick tira no máximo N por tick (configurável). Cheia: 503 e recibo recusado, sem
  efeito. "Aplicado" só depois do commit (expulsar: depois de a saída do personagem estar gravada; sancionar: sanção primeiro, sessão
  depois; aviso: depois de o tick o entregar).
- **Estados:** pedido → aceite → aplicado | recusado; "desconhecido" é a resposta ao `GET .../comandos/{id}` de um `id` nunca
  visto. Um estado final não recua. A resposta espera até 5 s: 200 com o recibo final ou 202 com `aceite`.
- **Vários canais:** o comando vai a qualquer core; quem não tem o jogador passa pelo cache partilhado **o corpo e a assinatura
  exatos**, nunca um comando já aprovado; o core que o tem volta a verificar assinatura e validade, executa e grava o resultado na mesma tabela; quem recebeu consulta-a. Um jogador que muda de core a meio é encontrado pela chave
  `account:core:` ou, falhando, o comando fica `aceite` até expirar e passa a recusado.
- Cada comando, recusado ou não, deixa registo no log do GM (S2-49) com o autor do pedido.

### 5. Conta do jogador

Registo, confirmação de email, mudança de palavra-passe, pedido e cancelamento de apagar conta: pertencem ao serviço de login e à
tabela de contas (novas colunas e migração). **Fora da primeira entrega.**

## Entrega em partes

1. **Leitura e base** (este ADR e o código que o acompanha): servidor interno, credenciais, limites, `GET /estado`, `/saude`,
   `/personagens/{id}`, `/contas/{id}`, `/contas/{id}/sancoes`, `/sancoes`, `/jogadores`, `/contas/procurar-email`,
   `/comandos-gm`, `POST /contas/verificar`.
2. **Comandos:** assinatura, tabela de recibos, fila para o tick, os quatro tipos, limites por autor, vários canais.
3. **Conta do jogador** (registo, email, palavra-passe, apagar), acessos (`/contas/{id}/acessos`), movimentos de itens (S2-48), dados
   pessoais e rankings.

## Alternativas

- **Redis como canal:** não; quem lá chegasse mandava no jogo.
- **Um serviço de gestão separado com acesso à base:** duplicaria as regras e mudaria a base sem passar pelo tick e pela fila.
- **gRPC:** mais uma dependência e mais um formato; o cliente da web já fala JSON sobre HTTP.
- **Sem assinatura (só credencial):** uma credencial roubada passava a mandar no jogo; a assinatura vive só no Admin.

## Em aberto

- A conta à espera de ser apagada entra no jogo durante os 30 dias? O que se guarda de uma conta sancionada que é apagada?
- Uma conta com o email por confirmar entra no jogo?
