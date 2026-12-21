# Trades between players

Packets: CG 0x1B (`ExchangeRequest`) and GC 0x2A (`ExchangeReply`). Code: `PlayerUtils/Trade.cs`.

## Rules

- A click on another player opens the window on both sides at the same time. There is no request or answer, as in the original.
- The window has 12 cells (4x3). An item takes its real height (1 to 3 cells).
- Each side adds and removes items, sets the yang offered (each value replaces the previous one; 0 is ignored), accepts or cancels.
- Each player opens at most one trade per second.
- It only opens at a distance under 1000, on the same map, with both alive and with no shop, quest window, sash window or other trade.
- Only items from the bag go, without the `GIVE` flag and outside any other window. An item in the window does not move, get used, dropped, destroyed, sold or equipped (`IsHeld`). An item with a write in progress (being used, dropped, sold or placed) does not go either; if one starts after the offer, the final step cancels the trade.
- The yang offered does not go over what the player has. A player who would end up with 2,000,000,000 or more, and with more than they had, is refused; one who only gives, or is already at the limit and receives nothing, is not.
- It cancels by itself on distance, death, map change, leaving the game, closing the connection, choosing a character and server shutdown.
- The client is not trusted: positions, cells, amounts, unknown subheaders and out-of-order packets are ignored without closing the connection.

## Same as the original

Window and cells, distance, no request step, yang that replaces the value, `Accept` reset to zero when something changes, full cancel if the final step fails, `GIVE` flag.

## Better than the original

- A change after an accept voids both accepts and warns the other player (the original blocked the change).
- The final step checks everything again against the real state of the bags (owner, cell, amount, sockets, bonuses, yang), not against what the window showed.
- The space counts the items that leave the bag, so two full bags can trade.
- The write is one single unit with both characters (one row per character, also for the one that only gives or only receives). If the database refuses it, neither side keeps the trade and both sessions end; on the next login each reads what the database has.
- Before an accept is counted, both sessions must be the current ones and the write queue must be accepting.
- What arrives through a trade is not dropped, sold, used or given, and the yang received is not thrown on the ground, until the database decides the unit; so a refused unit never leaves the same thing twice.
- The log has one line per item traded (id, vnum, amount, from whom to whom) and one summary line.
- The bag position is not revealed to the other player when an item is removed.

## Messages

- `Este item não pode ser trocado.` / `Este item está em uso e não pode ser trocado agora.`
- `O item não cabe nesse lugar da janela de troca.`
- `Não podes trocar agora.` / `{nome} não pode trocar agora.` / `Estás demasiado longe para trocar.`
- `{nome} já está a trocar com outra pessoa.` / `Não tens esse yang.`
- `Espera um segundo antes de abrir outra troca.`
- `A troca ainda está a ser guardada. Tenta outra vez daqui a pouco.` (when dropping yang)
- `{nome} ficaria com demasiado yang.`
- `{nome} alterou a troca. As aceitações foram anuladas.`
- `{nome} cancelou a troca.`
- `A troca foi cancelada: estão demasiado afastados.` / `{nome} morreu.` / `{nome} saiu.`
- `A troca foi cancelada: {nome} não tem espaço no inventário.`
- `A troca foi cancelada: um item de {nome} mudou.` / `{nome} já não tem o yang oferecido.`
- `Troca concluída com {nome}.`

Out of scope: won (F2-12).
