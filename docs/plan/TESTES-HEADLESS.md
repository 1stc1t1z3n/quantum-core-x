# Testes headless (sem abrir o client)

Objetivo: os testers (humanos e agentes) testam tudo em background, sem abrir o client
gráfico. Um "bot" fala o protocolo do Metin2 exatamente como o client real.

## Peças

### 1. `src/Tools/QuantumCore.HeadlessClient` (biblioteca)
Dono: `protocol-engineer`.

- Reutiliza as classes de `Libraries/QuantumCore.Protocol/Packets/Game` com a direção invertida: o bot serializa os
  pacotes `INCOMING` e desserializa os `OUTGOING`. Se o gerador só gerar um sentido, acrescenta-se
  uma opção ao `QuantumCore.Protocol.Generators` para gerar os dois (ativa só neste projeto).
- Implementa o fluxo real: handshake (com o acerto de tempo), login na auth (`LoginRequest`
  com a chave XTEA), `TokenLogin` no jogo, lista de personagens, criação, seleção, `EnterGame`,
  bytes de sequência nos pacotes com `Sequence = true`, resposta a `Ping`.
- API de alto nível, assíncrona e com timeouts:

```csharp
await using var bot = await HeadlessClient.ConnectAsync(server, "conta1", "pw");
var hero = await bot.CreateOrSelectCharacterAsync("Lusitano", EPlayerClassGendered.SURA_MALE);
await bot.EnterGameAsync();
await bot.MoveToAsync(x, y);
var hit = await bot.AttackAsync(targetVid);         // espera pelo DamageInfo
await bot.Chat("olá");
var msg = await bot.WaitFor<ChatOutcoming>(p => p.Message == "olá", TimeSpan.FromSeconds(2));
```

- Regista todos os pacotes enviados e recebidos (para anexar a relatórios de bugs).

### 2. `src/Tests/E2E` (cenários)
Dono: `qa-automation`.

- Cada teste arranca um servidor isolado em processo (`Executables/Single`), com SQLite numa
  pasta temporária, cache em memória e portas livres aleatórias, para os testes correrem em
  paralelo e no CI sem Docker.
- Acesso ao estado do servidor para asserções (ex.: HP do monstro, itens na BD) através do
  `IServiceProvider` do host de teste.
- Cenários mínimos do sprint 1: login completo; dois bots veem-se; movimento chega aos vizinhos;
  ataque a um monstro dá dano e XP; drop e pickup; reconectar mantém posição e inventário;
  whisper; party; desligar a meio de uma troca não duplica itens.

### 3. `src/Tools/QuantumCore.LoadTest` (carga)
Dono: `qa-performance`.

- Liga N bots com comportamentos simples (andar aleatoriamente, atacar o monstro mais próximo,
  falar de vez em quando) durante T minutos e produz um relatório: tick médio/p99, ticks
  atrasados, CPU, memória, GC, bytes por jogador, erros e desligamentos inesperados.
- Corre contra o `Single` local ou contra a stack Aspire/Docker.

## Como correr

```bash
cd src
dotnet test Tests/E2E                                   # todos os cenários, em background
dotnet run --project Tools/QuantumCore.LoadTest -- --bots 250 --minutes 15
```

Os agentes usam `/verify`, que inclui os cenários E2E.

## Limites conhecidos

- O bot não substitui um teste visual: animações, UI e efeitos continuam a precisar do client
  real, de vez em quando, pelo `client-engineer`.
- A chave XTEA e os dados de protos do client são configurados localmente (variáveis de ambiente),
  nunca commitados.
