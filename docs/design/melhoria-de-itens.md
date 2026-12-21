# Melhoria de itens no ferreiro (refinar, +0 a +9)

Dono: `gameplay-engineer`. Data: 21 dez. 2026. Fase 2, item F2-03 (pacote CG 96 do S2-18). Código:
`ItemRefinement`, `RefineTables`, `PlayerEntity.Refine.cs`, `RefineRequestHandler`.

O jogador entrega um item ao ferreiro (arrasta-o para o NPC) ou usa um pergaminho sobre ele. O
servidor mostra o custo em yang, os materiais e a probabilidade; o jogador confirma; o servidor
sorteia, grava e só depois mostra o resultado.

## O que fica igual ao original

- **Cadeia de vnums:** o sucesso passa o item ao vnum seguinte (`UpgradeId` do `item_proto`, o
  vnum refinado), na mesma instância: **pedras (sockets) e bónus ficam**. O custo, a
  probabilidade e os materiais vêm da linha do conjunto de refinação do item (`UpgradeSet`).
- **Falha no ferreiro:** o item é destruído. Materiais e yang gastam-se sempre.
- **Pergaminho da bênção (tipo 2 do client):** na falha o item desce um nível em vez de ser destruído.
- **Pergaminho seguro (tipo 5 do client, sem pergunta de confirmação):** na falha o item fica como estava.
- **A probabilidade e o ritmo de progressão não mudam:** vêm só da tabela de dados (abaixo). O servidor
  não inventa nenhum valor de custo ou de probabilidade.
- **Quem refina:** o NPC 20016 (Ferreiro) e os dois ferreiros 20044 e 20045 (lista em `RefineTables.Blacksmiths`).

## O que é melhor

| Ponto | Servidor original | Aqui |
|---|---|---|
| Validação | ao abrir e, em parte, ao confirmar | **tudo é validado outra vez ao confirmar**: item (no inventário do jogador, na mesma célula, sem escrita em curso, não vestido, não expirado, fora da janela da faixa e de trocas), materiais, yang, distância ao NPC, nível de refinação, e se os valores mostrados ainda são os da tabela |
| Escrita | item, materiais e yang em passos separados | **uma só unidade de escrita** (ADR-003, 5a): o item, os materiais e o yang entram na base de dados na mesma transação, ou nenhum |
| Resultado | | **decidido e gravado antes de ser mostrado** (o client só vê o item novo, o yang e o resultado depois do commit) |
| Base de dados a recusar | | tudo volta ao que estava (vnum, quantidades, yang), o jogador é desligado como nas outras unidades (ADR-003 ponto 6) e vê "Não foi possível gravar a melhoria. Nada foi cobrado." |
| Pedido repetido | | a oferta é descartada antes do primeiro `await`: o segundo pedido não encontra nada e não faz nada |
| Item ocupado | | `IsHeld`: um item com escrita em curso, expirado, na janela da faixa (e, quando existirem, em troca) fica onde está |
| Probabilidade | | o client mostra o campo `prob` tal como o servidor o envia: **é a probabilidade real** |

## Fluxo

1. Ferreiro: o client envia `ITEM_GIVE` (CG 83) para o NPC; o servidor, se o NPC é um ferreiro, não abre
   diálogo de quest. Pergaminho: `ITEM_USE_TO_ITEM` (CG 60) com um pergaminho de `refine_scrolls.txt`.
2. O servidor valida o item e responde com `TPacketGCRefineInformationNew` (GC 119): tipo, célula, vnums,
   custo, probabilidade e até 5 materiais. Nada muda no estado.
3. O client mostra a janela e, ao aceitar, envia `TPacketCGRefine` (CG 96) com a célula e o tipo. `255, 255`
   cancela.
4. O servidor descarta a oferta, valida tudo de novo, sorteia (`1..100 <= prob`), grava numa unidade e
   envia: o item (`SetItem` ou remoção), os materiais, o yang, uma mensagem e o comando `RefineSuceeded` ou
   `RefineFailed` (os que o client já conhece).

Os materiais são tirados por ordem de célula, de qualquer pilha do inventário (nunca o próprio item, nunca
um item ocupado).

## Pacotes (structs C++ do client, pack 1)

```c
typedef struct SPacketCGRefine { BYTE header; BYTE pos; BYTE type; } TPacketCGRefine;       // 96, 3 bytes + sequência

struct TMaterial { DWORD vnum; DWORD count; };
typedef struct SRefineTable {
    DWORD src_vnum; DWORD result_vnum; BYTE material_count; int cost; int prob;
    TMaterial materials[5];                                                                  // 57 bytes
} TRefineTable;
typedef struct SPacketGCRefineInformationNew {
    BYTE header; BYTE type; BYTE pos; TRefineTable refine_table;                             // 119, 60 bytes
} TPacketGCRefineInformationNew;
```

O `TPacketGCRefineInformation` (GC 95, sem `type`) existe também no client, mas só o 119 diz o tipo ao client
(0 ferreiro, 2 bênção, 3 destrói, 5 sem pergunta), por isso só enviamos o 119.

## Mensagens (PT-PT)

| Situação | Mensagem |
|---|---|
| Item no nível máximo ou sem refinação | Este item já está no nível máximo ou não pode ser melhorado. |
| Sem linha na tabela | Este item não pode ser melhorado aqui. |
| Ferreiro longe (mais de 2000) | O ferreiro está longe demais. |
| Item mudou de célula, vestido ou de outro jogador | O item mudou de sítio. Mostra-o outra vez. |
| Item ocupado | Este item não está disponível agora (em troca, na janela da faixa, expirado ou a ser gravado). |
| Célula ou tipo diferentes da oferta | O pedido não corresponde à melhoria que foi mostrada. |
| Valores diferentes da oferta | Os valores da melhoria mudaram. Mostra o item outra vez. |
| Sem yang | Não tens yang suficiente: a melhoria custa N. |
| Sem materiais | Faltam materiais: Nx NOME. |
| Base de dados recusou | Não foi possível gravar a melhoria. Nada foi cobrado. |
| Sucesso | A melhoria correu bem: NOME. |
| Falha no ferreiro | A melhoria falhou e o item foi destruído. |
| Falha com bênção | A melhoria falhou e o item desceu um nível: NOME. |
| Falha sem perda | A melhoria falhou. O item ficou como estava. |

## Dados: `refine_proto.txt` e `refine_scrolls.txt` (opcionais)

A `refine_proto` do original está na base de dados e ainda não foi extraída (BAL-08). Até lá o servidor lê dois
ficheiros opcionais da pasta de dados; sem o primeiro nada se refina, sem o segundo só funciona o ferreiro.
`#` começa um comentário; uma linha inválida é ignorada e registada; de um conjunto repetido vale a última linha.

`refine_proto.txt`, uma linha por conjunto, separada por espaços ou tabulações:

```
# conjunto  custo  prob  [vnum quantidade]...   (até 5 materiais; prob de 1 a 100)
7  10000  60  9001 3  9002 1
```

O conjunto é o `refine_set` do `item_proto` do item (`UpgradeSet`). `refine_scrolls.txt`:

```
# vnum  tipo   (blessing ou safe)
9100  blessing
9101  safe
```

Os testes usam só dados inventados como estes.

## Por confirmar

- Os vnums dos pergaminhos e as regras exatas dos pergaminhos de tipo 3 (o client avisa que destrói e fala de
  "percentagem de bónus") e 5 (o client não pergunta): só `blessing` e `safe` estão implementados, com a regra
  acima, deduzida do que o client avisa. Linhas com outro tipo são ignoradas.
- Se um pergaminho cobra yang e usa a mesma probabilidade da tabela (aqui: sim, igual ao ferreiro).
- O custo do original pode ter ajustes (bónus de desconto); aqui o custo é o da tabela.
- Que o `UpgradeId` e o `UpgradeSet` do `item_proto` que lemos são o vnum refinado e o conjunto de refinação.
- A descida da bênção usa o vnum anterior se o anterior aponta para este (a cadeia +0 a +9 tem vnums seguidos).
- A lista de ferreiros (20044 e 20045 vêm só dos nomes no ficheiro de nomes de NPCs).
- Roubo de falhas: o sorteio usa o `Random` da entidade (`SecureRandom` em produção).
- Nada disto foi experimentado com o client gráfico, só com o client headless.
