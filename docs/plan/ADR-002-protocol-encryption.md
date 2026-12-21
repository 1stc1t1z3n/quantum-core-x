# ADR-002 — Encriptação do protocolo e adaptação do client

Estado: **proposto** (19 dez. 2026)

## Contexto

Achado do S0-04 (PR #7): o nosso servidor **não encripta nada**.

- Não faz a troca de chaves do `_IMPROVED_PACKET_ENCRYPTION_` do Ulthar v2 (GC/CG 0xFB, GC 0xFA).
- As chaves XTEA do `LoginRequest.EncryptKey` e do `TokenLogin.Xteakeys` são lidas e ignoradas.
- O byte de sequência dos pacotes CG é lido e descartado sem validação (`PacketReader`).
- Resultado: a password (no `LoginRequest`) e o token de login (no `TokenLogin`) passam em claro.
  Em repouso a password está protegida (BCrypt), mas quem estiver no caminho (Wi-Fi público, ISP,
  máquina comprometida na rede) lê as duas coisas.
- Antes do S1-13 o token só expirava em 30 s **até ao primeiro uso**: o `TokenLoginHandler` tirava-lhe
  o TTL (`PersistAsync`) e o `PongHandler` renovava-o, e quem capturasse um `TokenLogin` em claro abria
  outra ligação **enquanto a vítima estivesse online**. **Desde o S1-13** o token é de uso único: o
  `TokenLoginHandler` apaga-o ao aceitar (`DelAsync`, só quem apaga fica com a sessão) e o fim da
  sessão, em qualquer fase, apaga `account:token`. Para não partir as transições entre cores, o
  `Warp` volta a emitir a mesma chave (30 s, uso único) **antes** de mandar o pacote
  (`SessionKeys.ReissueSessionKeyForWarpAsync`). Desde o S1-21 o token também fica ligado ao IP do
  socket que fez login na auth (IPv4 mapeado em IPv6 normalizado; sem cabeçalhos de proxy, que o client
  não envia), e o `Warp` reemite-o com o IP da mesma ligação: um `TokenLogin` de outro IP é recusado
  antes de a chave ser consumida. Quem estiver atrás do mesmo NAT que a vítima continua a poder usar
  uma chave capturada dentro dos 30 s do login ou de um warp; isso só a opção B fecha.
  Casos em que o IP do client muda legitimamente e o `TokenLogin` é recusado (o jogador volta a fazer
  login pela auth):
  - **NAT hairpin entre cores:** se a auth ou um core forem alcançados por um endereço público e outro
    core pela rede local (o mesmo router com e sem hairpin), o servidor vê o IP público numa ligação e o
    privado na outra. Os cores e a auth devem ser anunciados todos pelo mesmo caminho (`AdvertisedIpAddress`).
  - **CGNAT sem pooling "paired":** o operador pode dar um IP público diferente a cada ligação TCP do
    mesmo client (auth, jogo, warp). A RFC 6888 recomenda o pooling "paired" (o mesmo IP externo para o
    mesmo IP interno), mas nem todos os operadores o fazem.
  - **IPv6 temporário (RFC 8981) em sessões longas:** o sistema troca o endereço de origem periodicamente;
    um warp depois da troca chega de outro IP. Com o listener só em IPv4 (o caso de hoje) não acontece.
  Se estes casos aparecerem em produção, a alternativa é comparar só o prefixo (/24 em IPv4, /64 em IPv6),
  que se decide com dados de quantos `TokenLogin` são recusados por IP.
- Os logs também expõem segredos, hoje, independentemente da cifra (regra 8): os logs de debug
  `IN:`/`OUT:` (`PacketReader.cs`, cerca das linhas 94-100, e `Connection.cs`, cerca das 172-177)
  serializam o pacote inteiro em JSON, com a password do `LoginRequest` e os tokens do `TokenLogin`
  e do `LoginSuccess` (mudar o `ToString()` não chega, estes logs não o usam); e o Warning em
  `TokenLoginHandler.cs` (cerca da linha 64) regista o token **válido** da conta (`validSession`),
  ativo no nível por omissão. Corrigido no S1-13: os pacotes com segredos implementam
  `ISensitivePacket` e os `IN:`/`OUT:` só mostram o tipo; o dump de header desconhecido só mostra o
  tamanho; os Warnings do `TokenLoginHandler` já não têm chaves.

O que o client do Ulthar v2 faz (lido no source extraído fora do repo, `quantum-core-x-recursos`;
aqui só se descreve, regra 9):

1. Com a encriptação melhorada compilada, o client **não usa XTEA**: o caminho antigo (chave fixa
   no client, chaves XTEA geradas no login) fica desligado. Os campos XTEA do login seguem por
   compatibilidade de layout, mas não servem para nada.
2. Quem inicia a troca é o **servidor**: depois de um handshake válido, o servidor original, em vez
   de passar à fase de login/auth, envia um pacote GC 0xFB com dois comprimentos de 16 bits e até
   256 bytes de dados (as suas chaves públicas). O client gera as suas, calcula o segredo e responde
   com um CG 0xFB do mesmo formato (sem byte de sequência). O servidor envia GC 0xFA (4 bytes, em
   claro), liga a cifra e só depois muda de fase; o client liga a cifra ao receber o 0xFA.
3. A troca é Diffie-Hellman "unificado" (um par estático e um efémero de cada lado, ambos gerados
   por ligação) sobre o grupo MODP de 1024 bits com subgrupo de 160 bits do RFC 5114 (secção 2.1):
   cerca de 80 bits de segurança. **Não há autenticação do servidor**: nada no client fixa a chave
   pública do servidor.
4. Do segredo partilhado saem as chaves, os IV e a escolha do algoritmo, um por sentido, entre 14
   entradas (Twofish por omissão, RC6, MARS, Serpent, CAST-256, IDEA, 3DES de duas chaves,
   Camellia, SEED, RC5, Blowfish, TEA, SHACAL-2), todos em modo CTR, **sem MAC** (sem integridade).
   A biblioteca no client é o Crypto++.
5. **Se o servidor nunca enviar 0xFB, a cifra nunca liga** e o client fala em claro. Ou seja, pela
   leitura do source, o binário do Ulthar v2 deve funcionar com o nosso servidor tal como está.
   Isto corrige a suposição do PR #7 ("o client espera a troca de chaves"): falta confirmar com o
   binário real no S0-02.
   Nota para o S0-02: o CG 0xFC (`TIME_SYNC`, que o original aceita em todas as fases depois do
   handshake) não está registado no nosso servidor, por isso hoje um 0xFC é header desconhecido e a
   ligação fecha. A captura deve dizer se o binário do Ulthar v2 o manda; se sim, regista-se com
   `[PacketPhase]` em todas as fases, como o handshake.
6. O byte de sequência vem de uma tabela fixa de 32 768 bytes embutida no client e no servidor
   originais, e é ligado pelo root Python (`net.SetPacketSequenceMode`). O servidor original fecha
   a ligação se o byte não bater com a posição esperada da tabela.

Ao mesmo tempo, o Hélder pôs em cima da mesa **alterar o client para se adaptar ao nosso servidor**,
o que também resolveria as divergências de protocolo em disputa (`docs/qa/validacao-ulthar-v2.md`):
Attack 8 vs 48 bytes, AttackBroadcast 0xDC, HackCheck 255/256, preço do ShopItem 4/8 bytes.

## Opções

### A. Ficar em claro (estado atual)

Não iniciar a troca. Pelo ponto 5, não exige recompilar o client. (Compilar o client "sem
encriptação" seria pior: voltava ao XTEA com uma chave fixa conhecida, que o nosso servidor também
teria de implementar para nada.)

- Custo: zero.
- Risco: password e token legíveis por quem estiver no caminho. Inaceitável num servidor aberto
  à internet; aceitável em desenvolvimento, LAN e testes E2E **só com contas de teste** (na LAN,
  Wi-Fi partilhado incluído, quem estiver na mesma rede lê a password).

### B. Implementar no servidor a troca de chaves e a cifra que o client Ulthar v2 espera

Pacotes 0xFB/0xFA, DH unificado com o grupo do RFC 5114 (`System.Numerics.BigInteger.ModPow`
chega), derivação de chaves/IV/algoritmo como descrito acima, cifra CTR por sentido em cada ligação.

- Custo: L. A parte difícil são os 14 algoritmos: o .NET só traz AES e 3DES; o resto exige uma
  dependência nova (BouncyCastle cobre a maioria, MARS e os detalhes de alguns parâmetros por omissão
  do Crypto++, como as rondas do RC5 e a variante do TEA, ficam por confirmar). Cada sentido
  sorteia o seu algoritmo e a entrada por omissão também é Twofish: se faltar um algoritmo que não
  seja o Twofish, falham cerca de 14 % das ligações (perto de 1 em 7); se faltar o Twofish, cerca
  de 27 %. Ou seja, é preciso ter os 14.
- Layout por modo: com a cifra ligada, o client passa a mandar o byte de sequência também no Pong
  (0xFE), que hoje não tem `Sequence`. O pacote tem de ser lido conforme o estado da cifra, senão a
  ligação dessincroniza.
- Testes: vetores reais da troca capturados contra o servidor original na VM (caixa preta, sem
  copiar código) e ida e volta com o client headless, que passa a implementar o lado do client.
- Desempenho: CTR é barato; com o envio em lote do ADR-001 (passo 3) é uma cifra por `WriteAsync`.
- Ganho: protege a password e o token contra quem só escuta, que é a ameaça realista. Compatível
  com o binário do Ulthar v2 sem o alterar.
- Limites: sem autenticação do servidor, um atacante ativo no caminho faz man-in-the-middle; sem
  MAC, o tráfego cifrado pode ser alterado às cegas; sem KDF, as chaves e os IV saem diretamente dos
  bytes do segredo partilhado, e a escolha do algoritmo depende de dois desses bytes; 80 bits de
  segurança. É ofuscação forte, não segurança moderna.

### C. TLS ou túnel à frente do servidor

O client não fala TLS. Só funcionaria com um componente instalado no PC do jogador (proxy local,
launcher com túnel, VPN), que é mais um binário a distribuir e a manter, e que os jogadores
desligam ou não instalam.

- Para o client: não serve sozinho; só faz sentido junto com a opção D.
- Para as ligações internas (auth ↔ game, MySQL, Valkey) é a opção certa, e não depende do client.

### D. Adaptar o client ao nosso servidor (fork do client)

Manter um fork do client do Ulthar v2, compilado por nós, que fala o protocolo do nosso servidor:
cifra moderna e autenticada (por exemplo X25519 com a chave pública do servidor fixada no client e
AES-GCM ou ChaCha20-Poly1305) e os pacotes em disputa alinhados com o servidor.

O que exige:
- O source do client está disponível fora do repo
  (`quantum-core-x-recursos/ulthar-sf-v2/extracted/client_src`). Nada dele entra no repo do servidor
  (regra 9): o fork do client vive num repositório privado à parte.
- Compilar: solução Visual Studio antiga com dependências externas (Crypto++, Python 2.7 embutido,
  etc.). Ainda ninguém o compilou; é o primeiro risco a eliminar (S0-10).
- Distribuir aos jogadores: instalador e **patcher** com atualizações, assinatura dos ficheiros e
  forma de obrigar a versão certa (o servidor recusa versões antigas no pacote Version).
- Manter: cada correção no client é um build, um patch e um teste manual; a equipa de agentes não
  corre o client em CI.

O que ganhamos:
- Segurança a sério no login (servidor autenticado, integridade), o que B não dá.
- Menos código de compatibilidade no servidor: o protocolo pode ser mais simples e igual nos dois
  lados, e as divergências em disputa ficam decididas por nós.
- Liberdade para funcionalidades que o client de hoje não suporta (Fases 2 e 4 do ROADMAP).

O que perdemos:
- Compatibilidade com os clients do Ulthar e oficiais que já existem: o jogador só entra com o
  nosso client.
- Tempo: um segundo produto a manter (client), com builds manuais e regressões visuais.
- Risco legal maior. O client, original ou alterado, é propriedade da Webzen e o source é vazado.
  Distribuir o client já é o risco principal do ROADMAP (secção 5); alterar o binário a partir do
  source vazado acrescenta que passamos a distribuir uma obra derivada desse source, e torna mais
  difícil a separação "a nossa engine é original, o client é do jogador". Isto não é parecer
  jurídico: é mais uma razão para falar com um advogado antes do beta aberto.

## Critério de decisão

O **servidor adapta-se ao client por omissão** (regra 4: o client é o contrato). Alterar o client
só vale a pena quando as três condições se cumprem:

1. O ganho não se consegue só no servidor (ex.: autenticação do servidor e integridade no login;
   uma funcionalidade que o client não consegue mostrar).
2. Já controlamos a distribuição: o client compila de forma reproduzível, há patcher e há versão
   obrigatória (S0-10 feito e aprovado).
3. O Hélder aceitou o risco legal acrescido, depois de o ouvir de quem sabe.

**Regra geral para as divergências de protocolo** (Attack, AttackBroadcast, HackCheck, ShopItem):
a referência é o **binário que distribuímos aos jogadores**. Enquanto não houver fork do client,
esse binário é o do Ulthar v2 tal como está, e decide-se pela captura de tráfego do S0-02, nunca
pelo source nem pelo que o fork "acha". Cada pacote fica com o teste de bytes do S0-09 a fixar o
layout capturado. Se um dia houver fork do client, a mudança de layout entra nos dois lados no
mesmo patch, com a versão do client incrementada.

## Recomendação

1. **Agora (desenvolvimento): opção A**, documentada como insegura. O byte de sequência continua
   sem validação: validá-lo exigia copiar a tabela do client para o repo (regra 9) e não protege
   nada contra quem usa o próprio client (bots e injetores mandam pelo mesmo caminho).
2. **Mitigações no servidor que não dependem do client** (já):
   - logs sem password nem token **em todos os níveis**: os `IN:`/`OUT:` de debug omitem ou mascaram
     `LoginRequest`, `TokenLogin` e `LoginSuccess`, o Warning do `TokenLoginHandler` deixa de
     registar o `validSession` e o `ToString()` do `TokenLogin` deixa de incluir o `Key`
     (regra 8; feito no S1-13);
   - token de uso único, invalidado ao desligar e reemitido pelo `Warp` antes de o pacote sair
     (feito no S1-13) e ligado ao IP da ligação (feito no S1-21);
   - limite de tentativas por IP e por conta, contando também os `TokenLogin` inválidos (hoje cada
     um só fecha a ligação).
3. **Antes do beta aberto: opção B**, ativável por configuração e obrigatória em produção. *(O
   [ADR-005](ADR-005-negotiated-cipher.md), proposto, substitui esta exigência se o client distribuído conhecer a
   cifra nova; a opção B volta a valer se se quiser aceitar um client que não a conhece.)* É a
   única que protege a password sem mexer no client nem aumentar o risco legal. A dependência nova
   (BouncyCastle ou equivalente) fica aprovada por esta ADR se o spike confirmar os 14 algoritmos.
4. **Opção C só nas ligações internas** (auth/game/BD/Valkey), quando houver deploy fora de uma
   rede privada.
5. **Opção D fica em avaliação**, não decidida: o S0-10 organiza o client e diz se compila e quanto
   custa mantê-lo. Se um dia o fork do client avançar por outras razões (funcionalidades da
   Fase 2/4), a cifra moderna entra nele e a B passa a modo de compatibilidade.

Itens de backlog a criar (o `producer` põe-nos no BACKLOG com IDs):

| Título | Dono | Est. | Critério de aceitação |
|---|---|---|---|
| Confirmar no S0-02 que o binário do Ulthar v2 entra no nosso servidor em claro, e capturar a troca 0xFB/0xFA contra o servidor original na VM (vetores de teste) | client-engineer | S | Captura guardada fora do repo; nota em `docs/qa/` com o resultado |
| Mitigações de login: token ligado ao IP e à sessão e invalidado ao desligar (as transições entre cores continuam a funcionar), rate limiting por IP e por conta a contar também os `TokenLogin` inválidos. Os logs ficam no S1-13 | security-engineer | S | Testes por regra: token usado de outro IP é recusado; transição entre cores continua a funcionar; nenhum log com token ou password em nenhum nível (Debug incluído) |
| Spike: os 14 algoritmos em CTR em .NET (BouncyCastle ou outro) dão os mesmos bytes que o Crypto++ | protocol-engineer | S | Teste por algoritmo com vetores conhecidos; lista do que falta |
| Troca de chaves 0xFB/0xFA e cifra por ligação no servidor e no client headless, ligada por configuração (incluindo o Pong com byte de sequência quando a cifra está ligada) | protocol-engineer | L | Teste com os vetores da VM; cenário E2E de login cifrado; benchmark sem regressão > 5 % |
| TLS nas ligações internas (auth/game, MySQL, Valkey) | devops-sre | S | Configuração documentada e testada no Aspire |

## Consequências

- Até ao item da opção B, nenhum servidor nosso deve aceitar jogadores fora de uma rede de confiança (ou, se o ADR-005 for aceite, até haver cifra obrigatória por essa via).
- Em servidores de desenvolvimento, só contas de teste: nenhum tester usa uma password que use
  noutro sítio.
- O client headless passa a ter de falar os dois modos (em claro e cifrado).
- A decisão sobre o fork do client fica separada desta: depende do S0-10 e do critério acima.
