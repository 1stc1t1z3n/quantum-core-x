# Trocas entre jogadores

Pacotes: CG 0x1B (`ExchangeRequest`) e GC 0x2A (`ExchangeReply`). Código: `PlayerUtils/Trade.cs`.

## Regras

- O clique noutro jogador abre a janela nos dois lados ao mesmo tempo. Não há pedido nem resposta, como no original.
- A janela tem 12 casas (4x3). Um item ocupa a sua altura real (1 a 3 casas).
- Cada lado põe e tira itens, define o yang oferecido (cada valor substitui o anterior; 0 é ignorado), aceita ou cancela.
- Só se abre a menos de 1000 de distância, no mesmo mapa, com os dois vivos e sem loja, janela de missão, janela da faixa ou outra troca.
- Só vão itens da mochila, sem a flag `GIVE` e fora de qualquer outra janela. Um item na janela não se move, usa, larga, destrói, vende nem equipa (`IsHeld`).
- O yang oferecido não passa do que o jogador tem. Ninguém acaba com 2 000 000 000 ou mais.
- Cancela sozinha por distância, morte, mudança de mapa, saída do jogo, fecho da ligação, escolha de personagem e encerramento do servidor.
- O cliente não é de confiança: posições, casas, quantidades, subcabeçalhos desconhecidos e pacotes fora de ordem são ignorados sem fechar a ligação.

## Igual ao original

Janela e casas, distância, sem passo de pedido, yang que substitui o valor, `Accept` zerado quando algo muda, cancelamento total se o passo final falha, flag `GIVE`.

## Melhor do que o original

- Uma mudança depois de um aceite anula os dois aceites e avisa o outro jogador (o original bloqueava a mudança).
- O passo final volta a verificar tudo no estado real das mochilas (dono, casa, quantidade, sockets, bónus, yang), não no que a janela mostrou.
- O espaço conta os itens que saem da mochila, por isso duas mochilas cheias podem trocar.
- A gravação é uma só unidade com os dois personagens (uma linha por personagem, também o que só dá ou só recebe). Se a base de dados a recusa, nenhum lado fica com a troca e as duas sessões terminam; no próximo login cada um lê o que a base tem.
- Antes de contar um aceite, as duas sessões têm de ser as atuais e a fila de escrita tem de estar a aceitar.
- Não se fuga a posição da mochila ao outro jogador ao tirar um item.

## Mensagens

- `Este item não pode ser trocado.`
- `{nome} ficaria com demasiado yang.`
- `{nome} alterou a troca. As aceitações foram anuladas.`
- `{nome} cancelou a troca.`
- `A troca foi cancelada: estão demasiado afastados.` / `{nome} morreu.` / `{nome} saiu.`
- `A troca foi cancelada: {nome} não tem espaço no inventário.`
- `A troca foi cancelada: um item de {nome} mudou.` / `{nome} já não tem o yang oferecido.`
- `Troca concluída com {nome}.`

Fora do âmbito: won (F2-12).
