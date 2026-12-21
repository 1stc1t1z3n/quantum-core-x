# ADR-005 — Cifra negociada: ECDH P-256, ECDSA e AES-GCM

Estado: **proposto** (dezembro 2026). Item S2-27; toca nos S2-13, S2-14, S2-28 e S2-35. Continua o
[ADR-002](ADR-002-encriptacao-protocolo.md): o contexto (o protocolo original não protege os dados em trânsito, a
password e o token passam em claro) está lá e não se repete. Esta é a opção "D" do ADR-002 reduzida ao que interessa: uma
cifra moderna e autenticada, **opcional e negociada**, para os clients que a conhecem.

## Decisão

### 1. Negociação (quem a pede, quem não a conhece)

- O servidor **nunca inicia** nada: um client que não conhece a cifra recebe e envia os mesmos bytes de hoje.
  Quem quer a cifra pede-a, logo a seguir ao handshake (0xFF) e antes de qualquer outro pacote.
- Dois pacotes novos, de tamanho fixo (sem `wSize`, sem byte de sequência):

  | Header | Sentido | Nome | Corpo | Total |
  |---|---|---|---|---|
  | `0xF6` | client → servidor | `CipherHello` | versão (1), flags (1: bit 0 = o client exige a cifra), chave pública efémera do client, ponto P-256 não comprimido (65) | 68 |
  | `0xF7` | servidor → client | `CipherAccept` | versão (1), `keyId` (8), chave pública efémera do servidor (65), assinatura ECDSA r‖s (64) | 139 |

  Struct C++ equivalente a documentar no PR do passo 3: `TPacketCGCipherHello { BYTE header; BYTE version; BYTE flags;
  BYTE pub[65]; }` e `TPacketGCCipherAccept { BYTE header; BYTE version; BYTE key_id[8]; BYTE pub[65]; BYTE sig[64]; }`.
- Não colidem com `OriginalClientPackets` (0xF6 e 0xF7 não estão na tabela nem registados). O servidor só envia `0xF7` em
  resposta a um `0xF6`, por isso um client original nunca o vê, e o `0xF6` nunca vem de um client original. **A confirmar**
  contra a captura do S0-12 que o tráfego original não usa estes headers; se usar, escolhe-se outro par livre.
- Opção do servidor, por serviço (auth e game separados): `Cipher = Off | Optional | Required`.
  - `Off`: `0xF6` é header desconhecido, como hoje.
  - `Optional` (omissão): aceita `0xF6`; sem ele, fala em claro.
  - `Required`: antes de a cifra estar ligada só passam o handshake e o `0xF6`; qualquer outro pacote fecha a ligação.
    Quem não negoceia dentro do `LoginTimeout` fecha como já fecha hoje.
- **Quem está no meio não força a ligação sem cifra** por três razões em conjunto:
  1. A assinatura do servidor cobre o `CipherHello` do client (ver ponto 2): alterar as flags ou a chave é detetado.
  2. O client que conhece a cifra, quando o reino a exige, **não manda nada além do `0xF6`** até ter um `0xF7` válido;
     se o `0xF7` não vem (alguém descartou o `0xF6`), aborta, não recua para claro.
  3. Que o reino exige a cifra vem do manifesto assinado (S2-28), não da ligação: quem controla a ligação não o muda.
  Em `Optional` com um client que não exige, não há proteção contra o corte do `0xF6`: é o preço da compatibilidade e é por
  isso que a produção usa `Required`.

### 2. Autenticação do servidor

Um ECDH sem chave conhecida não protege de um atacante ativo; por isso o servidor assina.

- **Chave de assinatura fixa por reino:** ECDSA P-256, uma só para a auth e o game (as chaves efémeras da ligação já
  distinguem as sessões). `keyId` = os primeiros 8 bytes do SHA-256 da chave pública (SPKI).
- **Assinatura:** `ECDSA-SHA256( T )`, com `T = SHA-256("QCX-CIPHER-1" ‖ bytes do 0xF6 ‖ bytes do 0xF7 sem a assinatura)`.
  Liga as duas chaves efémeras e as flags, e uma resposta gravada não serve noutra ligação (a chave efémera do client é nova).
- **Onde se guarda:** a chave privada (PKCS#8) fica **fora do repo e fora da imagem**: ficheiro ou segredo montado
  (Docker/Aspire secret), com permissões só para a conta do serviço; o caminho vem da configuração. Lê-se no arranque,
  fica em memória, nunca vai para logs (só o `keyId`) nem para mensagens de erro. O repo ganha uma regra no `.gitignore`
  e uma verificação no CI que recusa ficheiros de chave privada.
- **Como roda:** a configuração admite duas chaves, `current` (assina) e `next`. Rotação: (a) gera-se a `next` e publica-se
  a sua pública no manifesto; (b) quando os clients já a conhecem (janela de atualização do patcher), o servidor passa a
  assinar com ela; (c) a antiga sai do manifesto. Chave comprometida: sai do manifesto de imediato e o reino passa a outra.
- **Como o client a conhece:** pelo **manifesto assinado do S2-28**: o manifesto traz a lista de `keyId` + chave pública
  aceites por reino e a flag "cifra obrigatória", e é ele próprio assinado por uma chave raiz **offline** que o client traz
  de origem (com a primeira chave de servidor, para o arranque). O manifesto tem validade; o client recusa um expirado.
  Trocar a chave raiz exige uma versão nova do client: fora do âmbito, fica em aberto.
- Se o `keyId` do `0xF7` não está na lista do client, ou a assinatura falha, o client fecha **antes** de enviar o login.

### 3. Derivação, nonces, erros

- `shared` = segredo bruto do ECDH P-256 (32 bytes, `DeriveRawSecretAgreement`).
- HKDF-SHA256, `salt = T`, `IKM = shared`, uma expansão por sentido: `info = "qcx c2s"` e `"qcx s2c"`, 36 bytes cada = chave
  AES-256 (32) + prefixo de nonce (4). Uma chave por sentido.
- **Nonce** de 12 bytes = prefixo (4) ‖ contador de 64 bits (8), por sentido, a começar em 0, +1 por registo, nunca
  enviado no fio. Os dois lados contam; um registo repetido, reordenado ou apagado tem o contador errado e falha a etiqueta.
- **Fim do contador:** cada chave serve no máximo 2^32 registos por sentido. Ao chegar lá a ligação **fecha** (o client
  volta a fazer login). Sem renegociação: a 100 registos/s são mais de um ano numa só ligação.
- **Qualquer falha fecha a ligação, sem recuperar:** etiqueta inválida, tamanho 0 ou acima do máximo, contador esgotado,
  ponto da curva inválido, assinatura inválida. Um Warning por segundo para todas as ligações (como `LogUnreadable`), sem
  bytes nem chaves.

### 4. Enquadramento

- Depois do `0xF7` o fluxo, nos dois sentidos, são só **registos**: `len (u16 LE)` ‖ texto cifrado (`len` bytes) ‖ etiqueta (16).
  Dados associados (AAD) = os 2 bytes de `len`. Custo fixo: **18 bytes por registo**.
- **Envio:** um registo por escrita em lote: o `WriteQueuedAsync` já junta o que o tick pôs na fila numa só escrita, e cifra
  esse bloco (partido em registos de até 16 384 bytes se for maior). É o único escritor, por isso o contador não precisa de
  trinco. Na fila, o `0xF7` leva atrás um marcador "cifra daqui para a frente": o que vem depois no mesmo lote já sai cifrado.
- **Receção:** só o `FillAsync` do `PacketReader.ReadBuffer` lê do socket. Com a cifra ligada lê para um buffer cru de tamanho
  fixo (`NetworkingConstants.BufferSize + 18`), espera pelo registo inteiro, decifra para o buffer de pacotes e o resto do
  `ReadBuffer` não muda. O `len` do client acima de `BufferSize` (4096) fecha a ligação **antes** de ler o corpo: a memória
  não cresce com o valor declarado. O client parte o que envia em registos de no máximo esse tamanho.
- **Uma leitura com o `0xF6` e bytes cifrados a seguir:** o `0xF6` é tratado pelo próprio leitor (não passa por um handler
  noutra thread), que liga a cifra antes de ler mais. Os bytes que já estão no buffer depois do `0xF6` são **cifra**, não
  pacotes: passam do buffer de pacotes para o buffer cru e são lidos como registos. Um client correto só os manda depois do
  `0xF7`, mas um que os mande em pipeline não perde bytes. Do lado do client é o mesmo com o `0xF7`.
- **Custo, por jogador** (18 B por registo; as taxas são estimativas a medir no E2E, o máximo é o do tick a 100 Hz, ADR-001):

  | | registos/s | B/s |
  |---|---|---|
  | servidor → client, máximo (um registo por tick) | 100 | 1 800 |
  | servidor → client, típico (assume dados em 25 de 100 ticks) | 25 | 450 |
  | client → servidor (assume até 10 escritas/s) | 10 | 180 |

  Típico cerca de 0,6 KB/s, máximo cerca de 2 KB/s por jogador (1000 jogadores: 0,6 a 2 MB/s a mais). O aperto de mão são 207 bytes
  uma vez. O CPU está na secção de medições.

### 5. Auth e game

São ligações distintas, e **a negociação faz-se nas duas**, cada uma com as suas chaves (o `LoginRequest` tem a password; o
`TokenLogin`, a chave de sessão). O `Cipher` é uma opção de cada serviço; um warp ou uma troca de core é uma ligação nova com
uma negociação nova.
- **Byte de sequência:** não muda. Continua a ser lido e ignorado como hoje; a integridade e a ordem passam a vir do contador
  do registo. Em particular o `Pong` (0xFE) mantém o layout que tem hoje: a nota do ADR-002 (sequência também no `Pong`
  quando há cifra) vem do protocolo da opção B e não se aplica aqui.
- **Limites (S2-35):** contam pacotes depois de decifrados, no mesmo sítio de hoje. A cifra só acrescenta o custo por registo
  (abaixo); não muda os limites.
- **Timeouts:** a negociação cabe no `LoginTimeout`. Os de `Idle` e `Pong` olham para pacotes, e um `Pong` continua a ser um
  pacote dentro de um registo, por isso ficam como estão. O custo de CPU do aperto de mão (≈ 2 ms no servidor) fica atrás dos
  limites de ligações por IP que já existem (`ConnectionLimiter`).

### 6. O que se torna desnecessário

- **S2-13 (opção B do ADR-002): recomendo não o fazer agora.** Só serve binários que não conhecem esta cifra, e tem tudo o que
  o ADR-002 lista como limite: sem autenticação do servidor, sem integridade, 80 bits, 14 algoritmos e uma dependência nova
  (BouncyCastle), custo L. Esta cifra é mais forte e custa menos. Se os clients que distribuímos a conhecerem, o S2-13 não
  tem utilizador. Fica "por fazer", mas **adiado**, para só ser retomado se a produção tiver de aceitar um client que não a
  conhece; o spike S2-12 segue o mesmo destino.
- **S2-14 (TLS interno) continua necessário:** é outra ligação (auth ↔ game, MySQL, Valkey) e esta cifra não a toca.
- **S2-28 (manifesto assinado) passa a ser pré-requisito** de uma produção com `Required`: é onde o client aprende as chaves
  do servidor e que a cifra é obrigatória.
- **S2-35** segue como está.

### 7. Só .NET

Só `System.Security.Cryptography`: `ECDiffieHellman`, `ECDsa`, `HKDF`, `AesGcm`, `SHA256`, `RandomNumberGenerator`. Nenhuma
primitiva escrita à mão e nenhuma dependência nova. O .NET 10 (destino do client C# externo, S2-33) tem as mesmas APIs; a
confirmar no passo 1 com o CI a correr em `net11.0;net10.0`.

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

Cada passo é um PR pequeno e traz o seu teste (regra 6). Todos com os E2E headless, que passam a falar os dois modos.

1. **Primitivas** (classe interna em `QuantumCore.Protocol`, sem tocar na rede): derivação, nonce, registo (selar/abrir).
   Testes: vetores conhecidos (HKDF RFC 5869; AES-GCM NIST SP 800-38D/Wycheproof; ECDH P-256 RFC 5903), mais bytes exatos
   do `T` e do registo para entradas fixas.
2. **Chaves:** carregar a chave de assinatura da configuração, `keyId`, duas chaves (`current`/`next`) e o comando que gera o
   par; regra de `.gitignore` e verificação de CI. Testes: ficheiro em falta ou inválido impede o arranque sem imprimir a chave;
   o `keyId` é estável.
3. **Pacotes `0xF6`/`0xF7`** com teste de bytes, nota da struct C++ e `OriginalClientPackets` verificado.
4. **Servidor, leitura e envio:** o `FillAsync` e o `WriteQueuedAsync` com a cifra, o marcador na fila, `Cipher = Off | Optional
   | Required`. Testes: E2E com e sem cifra no mesmo servidor (`Optional`); `Required` recusa o client sem cifra e deixa o
   com cifra; o servidor `Off` trata o `0xF6` como header desconhecido; os bytes de um client sem cifra são idênticos aos de hoje.
5. **Client headless:** o lado do client, com `RequireCipher` e a lista de chaves aceites. Testes: assinatura inválida,
   `keyId` desconhecido e `0xF7` em falta abortam antes de mandar o login; o `0xF6` com as flags alteradas faz a verificação falhar.
6. **Casos de fio:** registo alterado (um bit em texto, etiqueta, `len`), repetido, apagado, reordenado, cortado a meio e
   `len` acima do máximo ou 0: todos fecham a ligação, nenhum pacote chega aos handlers; leitura que traz o `0xF6` e bytes
   cifrados a seguir; contador no limite (com o limite injetado pequeno nos testes); duas ligações não partilham chaves.
7. **Auth e game, manifesto e benchmark:** a negociação nas duas, a lista de chaves e a flag "obrigatória" do manifesto do
   S2-28, e o benchmark de envio e de receção sem regressão acima de 5 % com a cifra desligada (e os números com ela ligada).

## Em aberto

- Os headers `0xF6`/`0xF7` contra a captura do S0-12.
- A chave raiz: onde vive e como se troca (depende do desenho do S2-28).
- As taxas de registos por jogador são estimativas: medir no E2E e na carga.
- Que o client de produção aceite o formato de `CipherAccept` sem versões intermédias (a `versão` do pacote permite mudar).
