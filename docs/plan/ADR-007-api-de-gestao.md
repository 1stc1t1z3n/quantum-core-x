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
  minuto por âmbito de credencial (`Management:RequestsPerMinute:Site|Read|Command`; por omissão 6000, 600 e 120), uma ligação lenta não prende o serviço (tempos limite de cabeçalhos e de corpo).

### 2. Leitura

Lê da base de dados ou de cópias que o tick publica (um instantâneo imutável trocado por referência); **nunca espera pelo tick nem
toca no mundo**. Nunca devolve hash de palavra-passe, código de apagar personagem, IP nem, sem ser no pedido separado de dados
pessoais, o email. Pesquisa e paginação no servidor, com tamanho de página limitado; texto que pareça um email é recusado.

### 3. Palavra-passe para o site

`POST /contas/verificar` (âmbito `site`) usa **os mesmos contadores** do login (`LoginFailures`, por conta e por endereço, em IPv6
por /64), com o endereço do jogador que o Site manda (só se acredita nele porque vem com a credencial do Site). Responde
`certa`, `errada` ou `tentativas-a-mais`, igual para nomes que não existem (também se contam), e calcula sempre o hash, no máximo
num quarto dos núcleos ao mesmo tempo (acima disso, 429). O endereço tem de poder ser de um jogador: o da própria máquina é recusado.

### 4. Comandos assinados

`POST /gestao/v1/comandos` (credencial `comandos`), corpo JSON e assinatura em `X-Qcx-Signature` (ECDSA P-256, r ‖ s, sobre SHA-256 de
`"QCX-COMMAND-1" ‖ 0x00 ‖ bytes exatos do corpo`). As chaves públicas (no máximo duas, para trocar) estão em
`Management:Commands:PublicKeys`; sem nenhuma a rota não existe. O servidor verifica **antes de ler**, recusa campos desconhecidos ou
repetidos (400) e uma assinatura inválida com 403 e sem recibo. Depois decide outra vez, sem se fiar no Admin: validade pelo **seu**
relógio (no máximo 5 minutos no futuro), reino, lista fechada de tipos (`kick-character`, `send-notice`, `sanction-account`,
`lift-sanction`), a permissão que cada tipo aceita, o motivo (até 500), limite por hora **por autor e por tipo**
(`Management:Commands:MaxPerHour`, 30), e recusa agir sobre contas com permissões de GM (as de um grupo de permissões: a regra do
`RankedSanctions`). Cada comando assinado, recusado ou não, deixa uma linha em `management_commands` (base do jogo, 90 dias).

- **Recibo e repetição.** O `id` é a chave da linha. O mesmo `id` com o mesmo conteúdo (sem validade nem linha de auditoria) devolve o
  recibo guardado, também depois de um reinício, porque a decisão lê da base e não da memória. Com outro conteúdo devolve um recibo
  "recusado" e a linha guardada fica como estava. Um estado final nunca muda (`UPDATE ... WHERE estado = aceite`).
- **Recibo e efeito não cabem numa só unidade.** O recibo está na base do jogo e a sanção na do login. Por isso o `id` do comando vai
  para a sanção, numa coluna única (`CommandId`, e `RevokeCommandId` para levantar), e `ISanctionService.ApplyAsync`/`LiftAsync`
  aceitam-no e são idempotentes: o mesmo `id` devolve a mesma sanção. Isto muda a API dos plugins (ver `QUEBRAS-API.md`).
  O recibo grava-se **antes** do efeito ("aceite") e passa a "aplicado" **depois** de o efeito estar na base; não passa pela fila de
  escrita do tick porque nenhum dos efeitos é do mundo.
- **Reinício a meio.** No arranque (e de 10 em 10 segundos, se o login ainda não responde), um comando de sanção ou de levantar que ficou
  "aceite" **resolve-se perguntando ao login por esse `id`**: se a sanção existe fica "aplicado"; se não existe, nunca aconteceu e fica
  "recusado". Nunca se recusa às cegas. Chamadas que falham por o login não responder repetem-se (são idempotentes) e, esgotadas as
  tentativas, ficam "aceite" até esta resolução. Um **aviso** não deixa efeito na base: se o servidor cair entre o mostrar e o gravar do
  recibo, o recibo fica "recusado" (interrompido) mesmo que o aviso tenha sido mostrado. O mesmo para expulsar.
- **Execução.** O handler HTTP regista e põe o trabalho numa **fila limitada** (`Management:Commands:QueueSize`, 256); cheia, o comando
  fica recusado com recibo e a resposta é 503. Um só trabalhador executa por ordem. O que toca no mundo (mostrar o aviso) vai para a fila
  do tick, que leva **no máximo `Management:Commands:MaxPerTick` por tick** (4). Chamadas de rede e de base de dados nunca correm no tick.
- **Estados.** pedido (do lado do Admin) → aceite → aplicado | recusado. "Desconhecido" é a resposta 404 ao `GET /comandos/{id}` de um
  `id` nunca visto. A resposta espera até 5 s: 200 com o recibo final ou 202 com `aceite`.
- **Expulsar em qualquer core.** Resolve o personagem para a conta na base do jogo; a chave partilhada `account:token:{conta}` diz se
  está no jogo; publica-se `account:drop-connection` (já existente, de dentro do cluster), o core que tem a sessão fecha-a e grava o
  personagem, e o recibo só passa a "aplicado" quando a chave desaparece, o que acontece depois de gravar. Se o jogador muda de core
  durante o comando, a chave segue-o e o comando espera por ela, esteja onde estiver. Se não sair em 15 s, "recusado".
- **Aviso em todos os canais.** O core que recebeu mostra-o pelo tick e publica no cache partilhado **só o corpo e a assinatura exatos**; cada
  core volta a verificar assinatura, validade, reino e canal, e ignora um `id` que já mostrou. Nada vindo do cache vale sem a assinatura.
- **Sancionar:** o login grava a sanção (com o `id`) e só depois larga a sessão em todos os cores. O motivo do pedido é interno; o que o
  jogador lê vem no comando. Levantar confirma primeiro que a sanção é daquela conta.

### 5. Conta do jogador (credencial `site`)

Registo, confirmar email, mudar palavra-passe, pedir e desistir de apagar, e a verificação da palavra-passe. Pertencem ao login:
`accounts` ganha `EmailConfirmed` (as contas que já existem ficam confirmadas) e `DeletionDueAt`. Regras provisórias, ainda do dono do projeto:
conta nova do site nasce por confirmar e **não entra no jogo** até confirmar (o Site identifica-a na mesma); passadas 24 horas sem
confirmar o nome e o email ficam livres; pedir para apagar fecha a entrada no jogo logo e dá 30 dias (repetir não adia, desistir reabre);
bcrypt com custo 12; no máximo 5 registos por hora por endereço (IPv6 por /64); 30 mudanças de palavra-passe por minuto, todas registadas.
Mudar a palavra-passe apaga o token de login ainda por usar.

## Entrega em partes

1. **Leitura e base:** servidor interno, credenciais, limites por âmbito (o do Site muito maior), `/estado`, `/saude`, `/personagens/{id}`,
   `/contas/{id}`, sanções, `/jogadores`, `/contas/procurar-email`, `/comandos-gm` (página por instante e `id`), `/contas/verificar`.
2. **Comandos e conta do jogador** (este): assinatura, recibos, fila, os quatro tipos, limites, registo e o resto da conta.
3. **Fica para depois:** acessos, dados pessoais, rankings, movimentos de itens (S2-48), apagar de facto a conta ao fim dos 30 dias
   (é preciso apagar também os personagens na base do jogo) e o resumo (HMAC) do email de uma conta sancionada que se apaga.

## Alternativas

- **Redis como canal:** não; quem lá chegasse mandava no jogo.
- **Um serviço de gestão separado com acesso à base:** duplicaria as regras e mudaria a base sem passar pelo tick e pela fila.
- **gRPC:** mais uma dependência e mais um formato; o cliente da web já fala JSON sobre HTTP.
- **Sem assinatura (só credencial):** uma credencial roubada passava a mandar no jogo; a assinatura vive só no Admin.

## Em aberto

- Apagar de facto a conta ao fim dos 30 dias e o que guardar de uma conta sancionada que se apaga, para apagar e recriar não fugir à sanção.
- A lista de personagens da conta (para o dono) é do jogo; o login devolve-a vazia e a web junta as duas.
