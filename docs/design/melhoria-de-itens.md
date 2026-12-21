# Melhoria de itens no ferreiro (refinar, +0 a +9)

Dono: `gameplay-engineer`. Data: 21 dez. 2026. Fase 2, item F2-03 (pacote CG 96 do S2-18). Código:
`ItemRefinement`, `RefineTables`, `PlayerEntity.Refine.cs`, `RefineRequestHandler`.

O jogador entrega um item ao ferreiro (arrasta-o para o NPC) ou usa um pergaminho sobre ele. O
servidor mostra o custo em yang, os materiais e a probabilidade; o jogador confirma; o servidor
sorteia, grava e só depois mostra o resultado.

## O que fica igual ao original

Comparado, só para ler, com o source do servidor original (nada foi copiado; as regras estão escritas aqui com
palavras nossas).

- **Cadeia de vnums:** no `item_proto`, `UpgradeId` é o vnum refinado (o seguinte) e `UpgradeSet` é o conjunto
  de refinação (a linha da `refine_proto`). O sucesso passa o item ao vnum seguinte na mesma instância:
  **pedras (sockets) e bónus ficam**.
- **Ferreiro:** o item entregue ao NPC mostra a janela; na falha o item é destruído; materiais e yang gastam-se
  sempre. A probabilidade é a da tabela. Os ferreiros são 20016, 20044 (armas), 20045 (armaduras), 20046
  (acessórios) e 20091 (o segundo geral).
- **Só itens da mochila:** os vestidos nunca se refinam (o original só olha para a mochila).
- **O nível de refinação** é o número depois do último `+` do nome do item (+0 a +9).
- **Pergaminhos** (no original são itens `USE` de subtipo 2, e o primeiro valor diz o tipo). Todos cobram o
  custo da tabela e os materiais, e gastam-se sempre. O que muda é a probabilidade e o que acontece na falha:

| Tipo do original | Probabilidade | Na falha | Aqui (`refine_scrolls.txt`) |
|---|---|---|---|
| bênção | da tabela | desce um nível (ou fica, se não há nível abaixo) | `blessing` |
| ferro de Hyun | da tabela | o item deveria ser destruído | `destroy` |
| pergaminhos com probabilidade própria por nível (0 a 8) | por nível | desce um nível | `levels c0 ... c8` |
| de Musin e de memória | 100 %, limitados a certos níveis | (não falham) | `fixed 100 min max` |
| do dragão azul | 80 %, só para pedras de nível +4 | desce um nível | **não feito** (ver abaixo) |

- **Descontos e NPCs:** o único desconto do original está no edifício de refinação da guilda (10 % menos para
  quem é da guilda; três vezes mais para outro império). Casamento e Yongbi não entram na refinação. Aqui não há
  edifícios de guilda, por isso o custo é sempre o da tabela.
- **Limites do original:** não se refina com loja própria aberta, janela da faixa, cubo, janela de almas de
  dragão ou a mudar de mapa. Aqui: troca, janela da faixa, mudança de mapa, item ocupado ou expirado (ver abaixo).

### O que não copiámos, e porquê

- **Os números** (custos, probabilidades por nível, listas de materiais): ficam em ficheiros de configuração
  fora do repo. As probabilidades próprias dos pergaminhos também. O repo só tem o formato.
- **Ferro de Hyun:** o original mostra um aviso de destruição mas o código da falha, na prática, deixa o item
  (deve ser um esquecimento). Aqui destrói, como o aviso diz ao jogador.
- **Pergaminho do dragão azul** e o conjunto de refinação "501" que o original recusa para pergaminhos: são
  regras fixas no código do original para itens e conjuntos concretos. Quem as quiser configura-as com `fixed`.
- **Refinação "só yang" da torre dos demónios, refinação grátis da missão do nível 7, bloqueio de 5 minutos por
  evento e a falha das pedras de nível mínimo:** são ligações a missões e eventos que ainda não existem aqui.
- **A descida da bênção** usa o vnum anterior (`vnum - 1`) se esse aponta para o item atual; o original
  procura qualquer item cujo vnum refinado seja o atual. Para a cadeia normal (vnums seguidos) dá o mesmo.

## Melhor do que o original

O que fizemos de facto, e que o original não faz (ou faz em passos separados):

| Ponto | Original | Aqui |
|---|---|---|
| Validação | ao abrir e, em parte, ao confirmar | **tudo é validado outra vez ao confirmar**: item (no inventário do jogador, na mesma célula, sem escrita em curso, não vestido, não expirado, fora da janela da faixa e da janela de troca), materiais, yang, distância ao ferreiro (2000), nível máximo, se a oferta ainda é a mostrada |
| Escrita | item, materiais e yang em passos separados, gravados quando a BD calha | **uma só unidade de escrita** (ADR-003, 5a): o item, os materiais, o pergaminho e o yang entram na mesma transação ou nenhum |
| Resultado | | **decidido e gravado antes de ser mostrado**: o client só vê o item novo, o yang e o resultado depois do commit |
| Base de dados a recusar | | tudo volta ao que estava (vnum, quantidades, yang), o jogador é desligado como nas outras unidades e vê "Nada foi cobrado" |
| Pedido repetido | | a oferta é descartada antes do primeiro `await`: o segundo pedido não faz nada |
| Item ocupado | | `IsHeld`: escrita em curso, expirado, na janela da faixa ou da troca. Material recebido numa troca ainda por gravar não conta (está marcado) e a refinação espera que a troca esteja guardada |
| Troca | | quem está a trocar não abre nem confirma uma melhoria; se a troca abre depois da oferta, a confirmação é recusada |
| Probabilidade | o client mostra a da tabela mesmo quando o pergaminho usa outra | **mostra a real** (a do pergaminho, por nível) |
| Mensagens | | recusas com mensagem clara em PT-PT (tabela abaixo) |
| Sem ficheiros | | o servidor arranca, diz no log "Item refining is OFF" e o ferreiro responde "A melhoria de itens está desligada neste servidor." |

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
| Servidor sem tabelas | A melhoria de itens está desligada neste servidor. |
| Troca, janela da faixa ou mudança de mapa | Não podes melhorar itens durante uma troca, com a janela da faixa aberta ou a mudar de mapa. |
| Troca ainda por gravar | A troca ainda está a ser guardada. Tenta outra vez daqui a pouco. |
| Pergaminho fora dos seus níveis | Este pergaminho não funciona neste nível de melhoria. |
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

O conjunto é o `refine_set` do `item_proto` do item (`UpgradeSet`). `refine_scrolls.txt`, uma linha por pergaminho (`vnum tipo [números]`):

```
# vnum  tipo
9100  blessing                      # chance da tabela; falha: desce um nível
9101  destroy                       # chance da tabela; falha: destrói
9102  fixed 100 0 3                 # chance própria 100 %, só nos níveis 0 a 3 (os dois níveis são opcionais)
9104  levels 100 90 80 70 60 50 40 30 20   # nove chances, uma por nível 0 a 8
```

Os testes usam só dados inventados como estes.

## Por confirmar

- Os vnums dos pergaminhos de cada tipo e os seus números: vêm do ficheiro de configuração, que não temos.
- Se o `UpgradeId`/`UpgradeSet` do nosso carregador do `item_proto` está nas posições certas (a ordem dos campos
  coincide com a do original, mas só foi testado com protos inventados).
- A lista de ferreiros foi lida da enumeração do original; o NPC de cada região depende dos dados do mapa.
- A descida da bênção quando a cadeia de vnums não é seguida.
- Nada foi experimentado com o client gráfico, só com o client headless.
