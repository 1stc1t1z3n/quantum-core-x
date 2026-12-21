# ADR-006 — Manifesto assinado de atualizações e de chaves

Estado: **proposto** (dezembro 2026). Item S2-28. Continua o [ADR-005](ADR-005-negotiated-cipher.md): o manifesto é a origem das
chaves públicas de cada reino e do modo exigido, e de uma lista de ficheiros para atualizações. Não há servidor HTTP nosso.

## Decisão

### 1. Dois ficheiros, servidos como estáticos

- `manifest.json`: UTF-8, JSON, até 4 MiB. A assinatura é feita sobre **os bytes exatos do ficheiro**; ninguém o reescreve nem
  o normaliza antes de verificar.
- `manifest.json.sig`: 64 bytes, ECDSA P-256 (r ‖ s, IEEE P1363), em binário.
- Os ficheiros da lista ficam ao lado, em ficheiros estáticos atrás de HTTPS (nginx, Caddy ou um CDN). O HTTPS protege o
  transporte; **a confiança vem da assinatura**, por isso um CDN ou um espelho não precisam de ser de confiança.

### 2. Conteúdo

| Campo | Significado |
|---|---|
| `format` | 1. Outro valor: o client recusa (não tenta interpretar) |
| `version` | inteiro >= 1 que **só sobe** |
| `issuedAt`, `expiresAt` | UTC. `expiresAt - issuedAt <= 14 dias` (validade curta) |
| `files[]` | `path` (relativo, `/`), `sha256` (hex minúsculo, 64), `size` (bytes) |
| `realms[]` | `id` (o mesmo `Realm` do servidor, 1..255), `cipherRequired`, `auth` e `game`, cada um com `address` (`host:porta`) e `keys`: 1 ou 2 entradas, sem repetidas (a atual e a seguinte, para a rotação do ADR-005), cada uma com `fingerprint` (hex dos 8 bytes do ADR-005) e `publicKey` (SPKI P-256, base64). O client escolhe a chave pelo `fingerprint` do `CipherAccept` |
| `nextSigningKey` | opcional: a chave pública (SPKI, base64) que assinará a seguir |

Todos os campos são obrigatórios (menos o último): um `cipherRequired` em falta **não** vale `false`. Campos desconhecidos,
propriedades repetidas e nomes com outras maiúsculas recusam o manifesto. O `fingerprint` tem de ser o da `publicKey`; a chave
tem de ser P-256.

Só entram no manifesto reinos com a cifra em `Optional` (`cipherRequired: false`) ou `Required` (`true`); um reino em `Off` não
entra. A auth e o game do mesmo reino usam o mesmo modo.

### 3. Assinatura e contexto

`digest = SHA-256("QCX-MANIFEST-1" ‖ 0x00 ‖ bytes do ficheiro)`, `sig = ECDSA-SignHash(digest)`. O contexto é próprio: a
assinatura da cifra (ADR-005) é sobre uma transcrição que começa por `"QCX-CIPHER-1"`, por isso uma não serve como a outra, ainda
que a chave fosse a mesma. **Não é a mesma chave**: a chave de assinatura do manifesto é uma chave raiz **offline**, distinta
das chaves de assinatura da auth e do game, que vivem nos servidores.

### 4. O que o client faz

Por esta ordem, e qualquer falha deixa o client com o **último manifesto bom** (ou, se não há, sem entrar):

1. Tamanho acima de 4 MiB ou vazio: recusa.
2. **Assinatura** contra as chaves de assinatura que o client conhece (a atual e a seguinte). Inválida: recusa, **sem
   interpretar o conteúdo**.
3. Só então lê o JSON e valida: `format`, validade máxima, `fingerprint`/chaves, `realms` sem ids repetidos, caminhos e hashes.
4. **Expirado** (`now >= expiresAt`): recusa. Um `issuedAt` mais de 10 minutos no futuro: recusa.
5. **Mais antigo** do que o maior `version` já visto: recusa. A mesma versão só é aceite **com o mesmo conteúdo**: o client guarda
   a versão e o SHA-256 do ficheiro ao passar a usar o manifesto, e a mesma versão com outro hash é recusada (a versão não
   serve para trocar o conteúdo). Um manifesto novo leva sempre uma versão mais alta.
6. Um ficheiro descarregado só é guardado se o tamanho e o SHA-256 forem os do manifesto.

**Um client sem manifesto válido não toma chaves nem modo de lado nenhum.** Em particular, não recua para `Optional` nem para
"sem cifra" por não conseguir ler o manifesto. Se já tem um manifesto bom ainda dentro da validade, usa-o; se expirou, não liga a
reinos com cifra exigida e diz ao jogador que tem de atualizar. Retirar uma chave comprometida funciona porque o manifesto novo
tem versão mais alta e o antigo expira em no máximo 14 dias.

### 5. Caminhos

Recusados: um caminho que é ficheiro e também pasta de outro (`a` e `a/b`, sem distinguir maiúsculas), vazios, absolutos (`/x`, `\x`, `//servidor/x`), com `\`, com `..` ou `.`, segmentos vazios, letra de unidade ou fluxo
(`:`), carateres `* ? " < > |` e de controlo, nomes terminados em ponto ou espaço, nomes reservados do Windows (`CON`, `PRN`,
`AUX`, `NUL`, `COM0-9`, `LPT0-9`, também com extensão), mais de 240 carateres (100 por segmento) e **entradas repetidas, também
só por diferença de maiúsculas**. A resolução para disco confirma ainda que o caminho não sai da pasta.

### 5b. Notas de implementação para o client

- Descarregar sem seguir ligações simbólicas nem redirecionamentos para fora do servidor, e gravar primeiro num ficheiro temporário
  na mesma pasta, só renomeando depois de o tamanho e o hash conferirem.
- Um **relógio recuado** faz um manifesto expirado parecer válido: o client guarda também a data mais recente que viu e recusa um
  relógio anterior a ela, ou confirma a hora por outra via, antes de confiar na validade.
- Os caminhos são comparados byte a byte, sem normalização Unicode: o sistema de ficheiros pode normalizar (macOS), por isso o
  leitor recusa caminhos que não estejam em NFC.
- A chave de assinatura **seguinte** (`nextSigningKey` e a de reserva) também está offline, como a atual; nunca num servidor.

### 6. Rotação da chave de assinatura

O client traz de origem a chave atual e, quando já existe, a seguinte. O manifesto assinado pela atual pode anunciar a seguinte em
`nextSigningKey`; o client, depois de verificar, junta-a às que conhece. Para rodar: (1) publicar um manifesto com a chave
seguinte em `nextSigningKey`; (2) esperar que os clients o tenham (a janela de atualização); (3) passar a assinar com a seguinte
e anunciar uma nova "seguinte"; (4) a antiga sai das chaves conhecidas numa versão do client. Chave de assinatura
comprometida: não há remédio dentro do manifesto (quem a tem assina o que quiser); é preciso um client novo, por isso a chave
raiz está offline, num suporte que não está ligado a um servidor.

### 7. Implementação

- Biblioteca em `QuantumCore.Protocol` (`QuantumCore.Networking.Manifest`, alvos `net11.0` e `net10.0`, sem dependências novas):
  `ReleaseManifest`, `ManifestSigning` (`Sign`, `Verify`, `TryOpen`), `ManifestPath`. Usável pelo servidor, pelo client headless e
  por um client externo.
- Ferramenta `qc-manifest` (`src/Tools/QuantumCore.Manifest`): `keygen`, `create`, `sign`, `verify`. A chave privada é escrita
  só num ficheiro novo (nunca por cima de um existente, permissões só do dono onde o sistema o permite) e nunca vai para o log nem para
  a saída. O CI recusa cabeçalhos PEM de chave privada no repositório: os testes geram as chaves.
- O client headless recebe as chaves e o modo de um manifesto verificado (`CipherClientOptions.FromManifest`).
- Servir: ver `docs/docs/Guides/release-manifest.md`.

## Alternativas

- **Um servidor HTTP próprio**: não. Uma pasta estática serve, e nginx/Caddy/CDN tratam de TLS, cache e carga. Só se justificaria
  uma entrega com estado por jogador, que não é o caso.
- **JWS/JWT ou CMS**: dependências ou código de análise sobre dados ainda não verificados; aqui a assinatura é separada e a
  verificação precede a leitura.
- **X.509 e cadeias de certificados**: mais superfície do que uma ou duas chaves conhecidas de origem.

## Em aberto

- Onde o client guarda a maior versão vista e o manifesto bom (do client; o formato não depende disso).
- Transferência parcial/diferencial dos ficheiros (não é do formato).
- A memória do reino do ADR-005 pode usar o manifesto: um reino que já foi visto com `cipherRequired` não regressa.
