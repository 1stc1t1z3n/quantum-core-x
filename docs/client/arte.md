# Plano de arte do client

Dono: `art-director`. Data: 20 dez. 2026. Estado: plano, nenhum asset alterado.

Este ficheiro só resume o plano em texto. Pela regra 9 do `CLAUDE.md`, os assets do client (originais
ou derivados), as imagens, a auditoria completa e o inventário dos packs ficam no workspace privado
do client, que não tem remoto. Aqui não entra nenhum asset, imagem nem excerto de código.

## Estado atual

- O client (Ulthar SF v2) tem 28 packs, cerca de 53 mil ficheiros e 2 GB. A maior parte são
  modelos e animações Granny 2 (`.gr2`), texturas DDS e TGA, e scripts em texto (animações,
  modelos, efeitos, som, UI em Python 2.7).
- Já traz janelas para sash, pedras do Dragão (com o grau Mítico), lojas offline com pesquisa e
  caixa de vendas. Dos elementos, só mostra o elemento do monstro na janela do alvo; a página de
  elementos nos detalhes da personagem está desligada.
- O locale PT existe, mas o client arranca em inglês. Os textos dos sistemas acrescentados pelo
  Ulthar estão quase todos por traduzir no PT.
- A UI não tem escala: fonte Tahoma de 12 px e janelas com tamanhos fixos, desenhadas para 1024×768.

## Prioridades de UI/UX

1. Pôr o client em PT e traduzir os textos dos sistemas novos (lojas offline, pesquisa de lojas,
   detalhes da personagem, sash, switchbot).
2. Corrigir os erros de sentido e as chaves em falta no PT (mensagens de zona segura, opções,
   resistências elementais com três padrões diferentes, tooltips do inventário de 4 páginas).
3. Legibilidade em 1080p e 1440p: fonte maior pelo locale como medida provisória, e uma escala
   global da UI (100/125/150%) no client, com o `client-engineer`, depois do Direct3D 9.
4. Janelas de elementos: página de ataque e resistência por elemento nos detalhes da personagem e
   destaque dos bónus elementais nos tooltips. Talismãs só se o `game-designer` os incluir.
5. Rever as janelas de sash, pedras do Dragão e lojas offline que já existem: textos, coerência
   visual e cores das pedras que não dependam só da cor.

A lista de sistemas e as regras do servidor estão em [`docs/design/sistemas-do-client.md`](../design/sistemas-do-client.md).

## Ferramentas

| Formato | Ferramenta | Caminho limpo? |
|---|---|---|
| Modelos e animações novos | Blender (GPL-3.0), exportando glTF 2.0 | Sim |
| Texturas e UI | GIMP 3.x e Krita (GPL-3.0); `texconv` do DirectXTex (MIT) para DDS em lote | Sim |
| Scripts de animação, modelo, efeito e UI, `.sub`, locales | Editor de texto (locales em cp1252) | Sim |
| Som | Audacity (GPL) | Sim |
| `.gr2` (Granny 2) existentes | Leitura com opengr2 (MPL-2.0) ou Knit (conversão para glTF) | Só leitura |
| `.gr2` novos | Granny SDK da RAD (comercial) | **Não** sem licença |
| Malhas de efeito `.mde`, árvores SpeedTree `.spt`, terreno | Sem ferramenta pública ou com ferramentas sem licença | **Não** |

Decisões:

- **Não produzir `.gr2` novos.** Os modelos e animações novos fazem-se no Blender e guardam-se em
  glTF, para quando o client ler glTF em vez de Granny, que já está previsto no plano de
  modernização para o x64. O exportador de Granny que circula na comunidade é o da RAD sem licença e
  não se usa.
- Efeitos novos só com partículas e sprites. Árvores e mapas novos ficam para quando o client deixar
  o SpeedTree e tiver um editor de mapas nosso.
- Ferramentas de terceiros que vêm nos packs (unpackers, `dump_proto`) não se executam.

## Assets novos de raiz

- Partem de ficheiros de trabalho nossos (`.blend`, `.kra`, `.xcf`). Pode-se medir proporções e
  esqueletos nos originais, mas não se copiam geometria, UVs nem pixels.
- Recursos externos só com licença comercial e de modificação: CC0 de preferência (Poly Haven,
  ambientCG, Kenney), CC-BY com atribuição, fontes OFL. A licença verifica-se na página do recurso no
  dia do download.
- Cada asset tem uma linha num registo privado: ficheiro, autor, data, ferramenta, origem (de raiz ou
  derivado de outro asset nosso), licença, recursos externos usados e estado.
- A UI desenha-se a 2× o tamanho final, para a escala de 150% e 200% ficar nítida.

## Fontes consultadas (20 dez. 2026)

- opengr2: <https://github.com/arves100/opengr2>
- Knit: <https://codeberg.org/neptuwunium/Knit>
- LSLib: <https://github.com/Norbyte/lslib>
- Granny SDK (RAD): <https://www.radgametools.com/granny/sdk.html>
- Exportação DDS no GIMP 3.2: <https://docs.gimp.org/3.2/pt/file-dds-export.html>
