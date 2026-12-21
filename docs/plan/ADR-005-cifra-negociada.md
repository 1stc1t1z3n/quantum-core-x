# ADR-005 — Cifra negociada: ECDH P-256, ECDSA e AES-GCM

Estado: **proposto** (dezembro 2026). Item S2-27; toca nos S2-12, S2-13, S2-14, S2-28 e S2-35. Continua o
[ADR-002](ADR-002-encriptacao-protocolo.md): o contexto (o protocolo original não protege os dados em trânsito, a
password e o token passam em claro) está lá e não se repete. Esta é a opção "D" do ADR-002 reduzida ao que interessa: uma
cifra moderna e autenticada, **opcional e negociada**, para os clients que a conhecem.

**Relação com o ADR-002.** Este ADR substitui a recomendação 3 do ADR-002 (opção B obrigatória antes do beta aberto) **com a
condição de o client distribuído conhecer esta cifra**; a condição do beta passa a "cifra obrigatória em produção, por esta
via ou pela opção B". Se se quiser aceitar um client que não a conhece, a opção B volta a valer. As três condições do ADR-002
para alterar o client continuam válidas e a decisão é do dono do projeto.

## Decisão

### 1. Negociação

- O servidor **nunca inicia** nada: um client que não conhece a cifra recebe e envia os mesmos bytes de hoje. Quem a quer pede-a
  logo a seguir ao handshake (0xFF) e antes do login.
- Dois pacotes de tamanho fixo, sem `wSize` nem byte de sequência:

  | Header | Sentido | Nome | Corpo | Total |
  |---|---|---|---|---|
  | `0xF6` | client → servidor | `CipherHello` | versão (1), flags (1: bit 0 = o client exige a cifra, os outros a 0), chave pública efémera, ponto P-256 não comprimido (65) | 68 |
  | `0xF7` | servidor → client | `CipherAccept` | versão (1), `fingerprint` (8), chave pública efémera (65), assinatura (64) | 139 |

  C++ a documentar no PR 1: `TPacketCGCipherHello { BYTE header; BYTE version; BYTE flags; BYTE pub[65]; }` e
  `TPacketGCCipherAccept { BYTE header; BYTE version; BYTE fingerprint[8]; BYTE pub[65]; BYTE sig[64]; }`.
- Não estão em `OriginalClientPackets` nem registados. O servidor só envia `0xF7` em resposta a um `0xF6`. **A confirmar** contra a
  captura do S0-12; se o tráfego original os usar, escolhe-se outro par.
- **Opção `Cipher = Off | Optional | Required`, por serviço (auth e game).** Omissão `Off` (`0xF6` é header desconhecido). Com
  `Optional` ou `Required` **sem chave de assinatura válida o arranque falha** com uma mensagem que diz que chave falta.
  - `Optional`: aceita `0xF6`; sem ele, fala em claro.
  - `Required`: antes de a cifra estar ligada, do client só passam o handshake, o `0xF6` e o `StateCheck` (0xCE: é aceite antes do
    login, não leva segredos e a resposta sai em claro); qualquer outro pacote fecha a ligação. Do servidor, antes do `CipherAccept`,
    saem o handshake, a mudança de fase que diz ao client que o handshake acabou, o `Ping` e a resposta ao `StateCheck`: nada com
    segredos. A mudança de `Optional` para `Required` (ou o contrário) exige **publicar o manifesto com o modo novo antes** de mudar a
    opção, porque o modo entra na assinatura e o client toma-o do manifesto; está dito na documentação da opção. O client **não
    responde ao `Ping` enquanto a cifra não está ligada**: a resposta iria em claro e `Required` fecharia a ligação.
- **Quem trata o `0xF6`:** o `PacketReader` entrega-o como qualquer pacote e o ciclo de leitura da `Connection` trata-o
  ali, antes de ler mais; assim passa pelos limites de pacotes (S2-35) e pelo `IsClosed`. Só é válido **uma vez, com o handshake
  terminado e antes de chegar qualquer pacote que não seja o handshake ou o `StateCheck`**; um segundo `0xF6`, um fora dessa janela, ou um com a cifra já ligada, fecha a ligação (nunca
  renegoceia). A `Connection` passa ao leitor um `Stream` seu (ver ponto 4): o `IPacketReader` não muda de assinatura e não
  precisa de conhecer a fase, a opção nem a chave.
- **Depois de enviar o `0xF6` o client nunca recua para claro na mesma ligação** (o servidor já lê registos). Se o `0xF7` não vem,
  aborta. Em `Required` um client sem cifra fecha.
- **`Optional` e o recuo:** o client que não exige a cifra recorda "este reino já usou cifra" (fixação, como HSTS) e passa a
  exigi-la; o manifesto também o pode dizer. O que resta sem proteção: o **primeiro** contacto de um client que nunca viu o
  reino cifrado e o manifesto não diz nada, em que quem corta o `0xF6` leva o client a falar em claro. É o preço de `Optional`;
  por isso a produção usa `Required`, com a flag no manifesto (S2-28).

### 2. Autenticação do servidor

Um ECDH sem chave conhecida não protege de um atacante ativo, por isso o servidor assina.

- **Uma chave ECDSA P-256 por serviço** (auth e game, cada um com a sua; uma máquina comprometida só perde a sua).
  `fingerprint` (a impressão da chave) = primeiros 8 bytes do SHA-256 da chave pública (SPKI).
- **Transcrição**, concatenada por esta ordem, com cada campo de comprimento variável precedido do seu tamanho (u16 LE):
  `"QCX-CIPHER-1"`, serviço (1 byte: 1 = auth, 2 = game), identificador do reino (UTF-8), modo do servidor (1 byte: 1 =
  `Optional`, 2 = `Required`), os **68 bytes do `0xF6` tal como vão no fio, header incluído**, e os **75 bytes do `0xF7` até à
  assinatura (header, versão, `fingerprint`, chave pública), header incluído**. `T = SHA-256(...)`.
- **Assinatura:** `ECDsa.SignHash(T, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)` (r ‖ s, 64 bytes); o client
  verifica com `VerifyHash` e o mesmo formato. O client **reconstrói T**: o serviço, o reino e o modo são os que ele espera
  para o endereço a que ligou, não vêm do fio; um `0xF7` de outro serviço ou reino não verifica.
- **Chave privada (PKCS#8):** fora do repo e da imagem, num ficheiro ou segredo montado, com permissões só para a conta do
  serviço; lida uma vez no arranque, que confirma que é um par ECDSA P-256 válido (um ficheiro só com a chave pública dá uma
  mensagem própria). Nunca em logs (só o `fingerprint`). O CI recusa texto de chave privada no repositório: um passo do workflow
  existente faz `git grep` do cabeçalho PEM de uma chave privada, com exceção explícita para o teste que o escreve de propósito.
  A implementação do PR 2 tem **um `KeyFile` por serviço**; a configuração é `Hosting:Cipher` (base) com `Hosting:auth:Cipher` e
  `Hosting:game:Cipher` por cima, e uma secção que ninguém leia, uma chave desconhecida ou um `Mode` que não seja um dos nomes
  (número incluído, ou dois nomes separados por vírgula) falha o arranque.
- **Rotação:** a desenhada tem `current` (assina) e `next`: o servidor passa a assinar com a `next` quando os clients já a
  conhecem (janela de atualização); a antiga sai do manifesto depois. Até haver manifesto (S2-28) a rotação é trocar o `KeyFile`,
  depois de a chave pública nova estar publicada. Chave comprometida: sai do manifesto e o serviço muda de chave.
- **O client conhece as chaves pelo manifesto assinado do S2-28** (lista de `fingerprint` + chave pública por serviço e reino, flag
  "cifra obrigatória"), assinado por uma chave raiz offline que o client traz de origem. O manifesto tem um **número de versão
  que só sobe** (o client guarda o maior visto e recusa um mais antigo) e **validade curta**, para que retirar uma chave valha
  também para quem tem um manifesto antigo ainda dentro do prazo. O formato fica no S2-28 ([ADR-006](ADR-006-manifesto-assinado.md)); até lá a lista de chaves do client
  headless vem da configuração do teste.
- **Memória do reino (client):** um client que já falou com a cifra com um reino guarda-o e **recusa um servidor desse reino
  que responda sem ela** (nem em `Optional`): sem isto, quem se põe no meio tira a cifra a um client que a sabe usar. Não está
  no client headless (ver "Por fazer").

### 3. Derivação, nonces, confirmação

- Segredo ECDH bruto (32 bytes, `DeriveRawSecretAgreement`) e HKDF-SHA256 com `salt = T`: `info = "qcx c2s"` e `"qcx s2c"`,
  36 bytes cada = chave AES-256 (32) + prefixo de nonce (4). Uma chave por sentido; a chave efémera do servidor é **sempre nova**
  por ligação, nunca reutilizada.
- **Nonce** de 12 bytes = prefixo (4) ‖ contador u64 (8, **big-endian**), por sentido, de 0, +1 por registo, não enviado. Cada chave serve no
  máximo 2^32 registos por sentido: a ligação **fecha quando o próximo registo seria o 2^32** (o client volta a fazer login).
  Sem renegociação.
- **Confirmação das chaves:** o servidor manda, logo atrás do `0xF7`, um **registo vazio** (tamanho 0, só a etiqueta) e o client só
  envia o login depois de o decifrar. Prova que os dois derivaram as mesmas chaves. Um registo de tamanho 0 só é válido
  como **o primeiro registo do servidor, uma vez**; em qualquer outro caso fecha a ligação.
- **Qualquer falha fecha a ligação, sem recuperar nem distinguir a causa:** etiqueta inválida, `len` fora de 1..4096 (0 só como acima),
  contador no limite, ponto inválido, assinatura inválida. Sem resposta; um Warning por segundo para todas as ligações, sem
  bytes, pontos, chaves nem o texto da exceção.
- **Pontos recebidos:** validados antes de gerar a chave efémera: tamanho, versão, prefixo `0x04`, coordenadas < p e ponto na
  curva (importação por `ECParameters` + `Validate()`); P-256 tem cofactor 1. Segredo todo a zero é recusado.
- **Limpeza:** chaves de sessão e segredo ECDH em arrays zerados (`CryptographicOperations.ZeroMemory`) num `finally`, também nas
  falhas do aperto de mão; a chave efémera é descartada logo após a derivação; `AesGcm` (um por sentido, com etiqueta de 16
  bytes) e a chave privada descartados no fecho. É higiene, não defesa contra um dump com o processo vivo.

### 4. Enquadramento

- Depois do `0xF7` o fluxo, nos dois sentidos, são só **registos**: `len` (u16 LE, **1 a 4096**) ‖ texto cifrado (`len`) ‖ etiqueta (16);
  AAD = os 2 bytes de `len`. **18 bytes por registo.** O máximo de 4096 vale nos dois sentidos (o client headless usa o mesmo
  leitor); uma escrita maior parte-se em vários registos.
- A `Connection` dá ao leitor, e ao escritor, um `Stream` que embrulha o do socket e é transparente até a cifra ligar. O
  `ReadBuffer` e o `FillAsync` não mudam: a leitura do socket e a decifra ficam no embrulho, que tem o seu buffer cru (4096 + 18)
  e serve os bytes decifrados aos poucos, por isso o `ReadBuffer` não precisa de folga extra e a memória não cresce com o `len`
  declarado. O buffer cru e o de texto só se alugam quando a cifra liga e voltam ao pool limpos, também num fecho a meio; o
  `Dispose` espera que a leitura e a escrita em curso terminem. O `CanRead` do embrulho segue o do socket. **No client**, desde
  que pede a cifra e até ela ligar, o embrulho entrega um byte por leitura: o servidor manda o `0xF7` e o registo vazio na
  mesma escrita, e o `ReadBuffer` não pode ler para lá do `0xF7` para um buffer que não decifra. Com a cifra `Off` não há
  embrulho: o caminho é o de hoje, sem leitura, escrita, cópia ou alocação a mais.
- **Envio:** um registo por escrita em lote; o `WriteQueuedAsync` continua o único escritor, por isso o contador não precisa de
  trinco. O `CipherAccept` é o marcador, **num só elemento da fila**: o `SerializeQueued` pára nele, o que vem antes e o `0xF7` saem
  em claro **com o registo vazio na mesma escrita**, a cifra liga e o resto da fila sai cifrado (contador a 1). Nada pode ficar entre o `0xF7` e a
  ligação da cifra. As chaves publicam-se (barreira) antes de o elemento entrar na fila.
- **Bytes depois do `0xF6`:** o client não manda nada antes de decifrar o registo vazio. O leitor recusa um `0xF6` que não seja o
  último da leitura (bytes a seguir no buffer): a ligação fecha. Não há cifra a "recuperar" do buffer de pacotes.
- **Custo por jogador** (18 B por registo; as taxas são estimativas a medir no E2E; o máximo é o tick a 100 Hz, ADR-001):

  | | registos/s | B/s |
  |---|---|---|
  | servidor → client, máximo (um por tick) | 100 | 1 800 |
  | servidor → client, típico (dados em 25 de 100 ticks) | 25 | 450 |
  | client → servidor (até 10 escritas/s) | 10 | 180 |

  Típico ≈ 0,6 KB/s, máximo ≈ 2 KB/s por jogador (1000 jogadores: 0,6 a 2 MB/s). O aperto de mão são 207 bytes uma vez.

### 5. Custo do aperto de mão

Cerca de 2,1 ms de CPU no servidor (ver Medições), antes de qualquer login. Regras, com valores por omissão **configuráveis**:
1. rejeição barata primeiro (tamanho, versão, flags, prefixo, ponto) e só depois a chave efémera; a ficha do balde é cobrada
   **inteira antes** de importar o ponto e, se o pedido for inválido, devolve-se tudo menos a parte barata (um décimo): um pedido
   fora do orçamento é recusado sem gastar a importação, e pedidos válidos em simultâneo de um só endereço não ficam presos a
   meio da cobrança (em duas partes, cada um tirava a parte barata e nenhum o resto);
2. **teto de apertos em simultâneo**: `max(2, núcleos / 4)`; os que passam do teto esperam a sua vez até ao `LoginTimeout`
   (atrasam, não recusam);
3. **ritmo por IP**: balde de 100, reposição de 20/s (um IP partilhado por muitos jogadores, auth e game incluídos, não fica
   bloqueado até cerca de 50 jogadores; acima disso o client espera e repete); **ritmo global**: balde de 2000, reposição de
   500/s (cerca de um núcleo), com **25 % reservado** a endereços com um **login completo recente** (a auth deu o token, ou o
   game aceitou a conta; a memória tem teto de 10 000 endereços e validade de 30 minutos, configuráveis), para que um pico de
   apertos de endereços novos não deixe de fora quem já jogou aqui. Um endereço que usou menos de metade do seu
   balde pode tirar metade da reserva (toda enquanto não há logins em memória, como depois de um reinício); os outros só tiram
   acima dela. No pior caso, com o global esgotado por um pico, quem chega pela primeira vez espera a reposição, que são 500 por segundo. Quando o limite global recusa há um aviso no log, no máximo um por segundo. Acima do ritmo a ligação fecha e o client repete com espera
   **crescente e aleatória**;
4. **as recusas baratas também contam**, a um décimo do custo de um aperto completo.
- **Conta da entrada de 1000 jogadores depois de um reinício:** são 2000 apertos (auth e game), 2000 × 2,1 ms ≈ 4,2 s de CPU;
  cabem no balde global de 2000 e, com um teto de 5 apertos (20 threads / 4), saem em cerca de 0,85 s no relógio. Um IP com
  30 jogadores a entrar de uma vez gasta 60 do seu balde de 100. Ninguém é recusado, nem os que partilham o IP.
- Um client que manda o `0xF6` e pára cai no `LoginTimeout`.

### 6. Auth, game e o resto do protocolo

- **A negociação faz-se nas duas ligações**, cada uma com as suas chaves e a sua chave de assinatura. Um warp ou uma troca de
  core é uma ligação nova com negociação nova.
- **Byte de sequência e `Pong`:** não mudam; a integridade e a ordem vêm do contador do registo. A nota do ADR-002 sobre o
  `Pong` com sequência vem do protocolo da opção B e não se aplica.
- **S2-35:** conta pacotes depois de decifrados, uma só vez; o `0xF6` conta como os outros. **Timeouts:** a negociação cabe no
  `LoginTimeout`; `Idle` e `Pong` olham para pacotes e ficam como estão.

### 7. O que se torna desnecessário

- **S2-13 e S2-12: adiados**, com a condição da relação com o ADR-002 acima. A opção B não tem autenticação do servidor nem
  integridade, 80 bits, 14 algoritmos e uma dependência nova. Voltam se a produção tiver de aceitar um client que não conhece esta cifra.
- **S2-14** (TLS interno) continua, é outra ligação. **S2-28** é pré-requisito de `Required` em produção: guarda a lista de
  chaves por reino, a flag "cifra obrigatória", a versão que só sobe e a validade. **S2-35** segue como está.

### 8. Só .NET

Só `System.Security.Cryptography`: `ECDiffieHellman`, `ECDsa`, `HKDF`, `AesGcm`, `SHA256`, `RandomNumberGenerator`. Nenhuma
primitiva à mão nem dependência nova. Confirmar `AesGcm.IsSupported` no arranque. O .NET 10 (destino do client C# externo,
S2-33) tem as mesmas APIs: a confirmar no PR 1 com o CI a `net11.0;net10.0`.

## Medições

Confirmação local de que `AesGcm`, `ECDiffieHellman`, `ECDsa` e `HKDF` funcionam no Windows com .NET 11, e o custo de cada um.
Programa de consola descartável (não está no repo), `dotnet run -c Release`, melhor de 5 corridas de N repetições após
aquecimento, uma só thread, com o resto do PC em uso normal (por isso ordens de grandeza, não valores de referência).
Máquina: AMD Ryzen AI 9 365, 20 threads, Windows 11 (10.0.26300), .NET 11.0.1 (SDK 11.0.101).

- Corretude: HKDF com o vetor 1 do RFC 5869 devolve o resultado esperado; os dois lados do ECDH P-256 chegam ao mesmo
  segredo; AES-GCM decifra o que cifrou e **recusa** um byte alterado (`CryptographicException`).
- AES-256-GCM (chave de 32 bytes, etiqueta de 16, AAD de 2 bytes):

  | Registo | Cifrar | Decifrar |
  |---|---|---|
  | 64 B | 163 ns | 131 ns |
  | 512 B | 197 ns | 163 ns |
  | 4096 B | 434 ns | 462 ns |

- Aperto de mão: geração de chave ECDH 648 µs; derivação do segredo 725 µs; HKDF de 64 bytes 0,7 µs; ECDSA assinar 127 µs,
  verificar 106 µs. Lado do servidor completo (importar a chave do client, gerar a efémera, derivar, HKDF, assinar):
  **≈ 2,1 ms**; lado do client (gerar, derivar, HKDF, verificar): ≈ 1,6 ms.
- Leitura: a 100 registos/s de 512 B, cifrar custa ≈ 20 µs de CPU por segundo por jogador (1000 jogadores: ≈ 2 % de um núcleo);
  o aperto de mão é o custo que se nota, e só uma vez por ligação.

## Plano de implementação

Três PRs, cada um com os seus testes (regra 6).

1. **Primitivas e pacotes** (S/M). Derivação, nonce, registo (selar/abrir), validação do ponto, limpeza das chaves, `T` e a
   assinatura (P1363, `AesGcm` com etiqueta de 16), e os pacotes `0xF6`/`0xF7` com teste de bytes e a struct C++.
   Testes: vetores conhecidos (HKDF RFC 5869; AES-GCM NIST SP 800-38D/Wycheproof; ECDH P-256 RFC 5903); bytes exatos de `T` e do
   registo para entradas fixas; um `0xF7` de outro serviço, reino ou modo não verifica; pontos inválidos (fora da curva, infinito,
   prefixo 0x00/0x02/0x03, X ou Y >= p, segredo a zero) falham de forma uniforme e sem registar bytes; chaves zeradas
   também no caminho de erro.
2. **Chaves, servidor e client headless, na auth e no game** (M/L). Carregar as chaves (`current`/`next`, par válido, falha
   de arranque com mensagem clara, regra de CI), `Cipher = Off | Optional | Required`, o `Stream` que embrulha o socket, o
   `CipherAccept` num só elemento da fila, o limite do aperto de mão (teto, ritmo por IP e global), e o lado do client.
   Testes: E2E com e sem cifra no mesmo servidor; `Required` recusa o client sem cifra, deixa passar o `StateCheck` e o com
   cifra; `Off` trata o `0xF6` como desconhecido; os bytes de um client sem cifra iguais aos de hoje; o `0xF6` duplicado, fora
   da janela, com a cifra já ligada, truncado, a conta-gotas, com bytes depois, com versão ou flags desconhecidas; o client
   não envia login antes do registo vazio e nunca recua para claro; chave desconhecida, assinatura inválida e `0xF7` em falta
   abortam antes do login; rotação (`next`); ordem na fila (pacotes antes do `0xF7` em claro, depois cifrados, com o tick a
   enviar durante a negociação); registo alterado, repetido, cortado e `len` 0 ou 4097 fecham a ligação; inundação de `0xF6`
   respeita os limites; um client que manda o `0xF6` e pára cai no `LoginTimeout`; fecho a meio do aperto de mão e de um registo
   sem tarefas penduradas; logs de todos os casos de falha sem chaves, pontos nem conteúdo; `SendBenchmark` e `ReadBenchmark` com a
   cifra desligada dentro de 5 %.
3. **Restantes casos de fio e benchmark com a cifra ligada** (S). Dois registos num só `read`, um registo em segmentos de 1 byte,
   `len` no máximo e máximo + 1, etiqueta cortada, contador em limite - 1 e no limite (limite injetado pequeno), duas ligações
   sem chaves partilhadas, S2-35 sobre os pacotes decifrados, os números do benchmark com a cifra ligada.

A parte do manifesto (lista de chaves, flag, versão que só sobe, validade, recusa de um manifesto expirado ou mais antigo) é do S2-28, definida no [ADR-006](ADR-006-manifesto-assinado.md).

## Por fazer (parte 3)

Feito na parte 3 (S2-27): a reserva do balde global para endereços com login recente, o aviso do limite global, o contador
de endereços, a ficha cobrada antes do ponto, o buffer de envio limpo ao voltar ao pool com a cifra ligada (a `CipherStream.Sealing`;
desligada, `clearArray` é falso e nada se paga), o `Mode` com dois nomes que falha o arranque, os benchmarks com a cifra ligada
(`Game.Benchmarks`, `CipherBenchmark`) e os E2E do limite por endereço e da saída e nova entrada.

- Do client: a memória do reino e a lista de chaves do manifesto (S2-28), que o client headless ainda recebe pela configuração.
- Rotação com `next`: só depois do manifesto.

## Em aberto

- Os headers `0xF6`/`0xF7` contra a captura do S0-12.
- Onde vive a chave raiz do manifesto e como se troca (S2-28).
- As taxas de registos por jogador e os valores por omissão do ritmo de apertos são estimativas: medir no E2E e na carga.
