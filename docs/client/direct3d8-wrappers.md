# Wrappers de Direct3D 8 no client (DXVK e dgVoodoo2)

Guia para jogadores e testers que tenham problemas de gráficos ou de ecrã com o client no
Windows 11: ecrã preto, janela que não abre em ecrã inteiro, resolução errada, cintilação,
quebras de FPS ou crashes ao trocar de janela.

O client usa Direct3D 8, uma API de 2000 que o Windows 11 ainda suporta, mas mal. Um *wrapper*
é uma DLL que fica ao lado do executável do client: o jogo continua a pedir Direct3D 8 e o
wrapper traduz esses pedidos para uma API moderna (Vulkan no DXVK; Direct3D 11 no dgVoodoo2).
Não altera o executável nem os ficheiros do jogo, e desfaz-se apagando as DLLs.

O client do projeto traz os dois na pasta `wrappers\`, dentro da pasta do client. **Por omissão
nenhum está ativo**: o client usa o Direct3D 8 original do Windows. Este repositório só tem este
texto; as DLLs vêm com o client e não estão no repositório.

Informação confirmada nas páginas oficiais a 20 de dezembro de 2026.

## Qual escolher

| | DXVK 3.2.1 | dgVoodoo2 2.87.8 |
|---|---|---|
| Traduz para | Vulkan | Direct3D 11 |
| Licença | zlib (código aberto) | gratuito, código fechado |
| Requisito | placa e driver com Vulkan 1.4 | placa com Direct3D feature level 10.0 (recomendado 11.0) |
| Experimenta primeiro se... | tens uma placa recente com drivers atualizados | a placa é mais antiga ou o DXVK não arranca |

Só fica ativo um de cada vez: os dois usam um ficheiro `d3d8.dll`.

## Ativar e desativar

Na pasta `wrappers\` do client há três scripts. Basta fazer duplo clique:

| Script | O que faz |
|---|---|
| `ativar-dxvk.bat` | Copia `d3d8.dll` e `d3d9.dll` do DXVK (32 bits) para a pasta do client. |
| `ativar-dgvoodoo2.bat` | Copia `D3D8.dll` e `DDraw.dll` do dgVoodoo2 (32 bits) e, se ainda não existir, o `dgVoodoo.conf` por omissão. |
| `desativar-wrappers.bat` | Apaga esses ficheiros da pasta do client e volta ao renderer original. |

- Ativar um desativa primeiro o outro.
- Os scripts não pedem permissões de administrador e usam só caminhos relativos à pasta
  `wrappers\`, que tem de estar dentro da pasta do client.
- Só apagam ficheiros iguais, byte a byte, aos da pasta `wrappers\`. Se houver na pasta do client
  um `d3d8.dll`, `d3d9.dll` ou `DDraw.dll` diferente, não lhe mexem e avisam.
- O `dgVoodoo.conf` só é apagado se não o tiveres alterado. Se ficar, não tem efeito sem o
  dgVoodoo2.

Para confirmar que o wrapper está ativo:

- **DXVK:** cria a variável de ambiente `DXVK_HUD=fps,devinfo`. Aparece no canto um painel com o FPS
  e o nome da placa. Apaga a variável depois de confirmares.
- **dgVoodoo2:** por omissão aparece o logótipo do dgVoodoo no canto do ecrã. Para o tirar, abre o
  `dgVoodoo.conf` da pasta do client com o Bloco de Notas e, na secção `[DirectX]`, muda
  `dgVoodooWatermark = true` para `dgVoodooWatermark = false`.

## Se não funcionar

Em qualquer caso, `desativar-wrappers.bat` volta a pôr o jogo como estava.

**DXVK**

- **O jogo não abre ou fecha logo:** o DXVK 3.x exige Vulkan 1.4
  ([wiki Driver support](https://github.com/doitsujin/dxvk/wiki/Driver-support)). Atualiza o driver
  da placa no site da NVIDIA, AMD ou Intel. Se continuar, a placa não deve ter Vulkan 1.4
  (acontece muito com gráficos integrados Intel antigos): usa o dgVoodoo2.
- **Pequenos soluços nos primeiros minutos:** o DXVK compila shaders à medida que aparecem e
  guarda-os em cache (`%LOCALAPPDATA%\dxvk`). Fica mais fluido depois.
- **Anti-cheat:** o README do DXVK avisa que mexer nas DLLs do Direct3D pode ser tratado como
  batota em jogos online. Os wrappers que vêm com o client são os suportados pelo projeto; não
  assumas que outros servidores os aceitam.

**dgVoodoo2**

- **O logótipo não aparece e o jogo está igual:** o wrapper não entrou em ação. O autor explica que,
  em alguns sistemas, `d3d8.dll` ou `ddraw.dll` estão na lista *KnownDLLs* do registo do Windows e
  o sistema carrega sempre a versão dele. Não mexas no registo; reporta o caso e usa o DXVK.
- **Direct3D 12:** por omissão o dgVoodoo2 usa Direct3D 11 em PCs x86/x64. Não forces D3D12 no
  `dgVoodoo.conf`; o autor tem problemas conhecidos com D3D12 em 32 bits.
- **Erros de renderização:** o autor sugere escolher a placa virtual *GeForce 9800 GT* (na secção
  `[DirectX]`, `VideoCard = geforce_9800_gt` em vez de `internal3D`), porque a placa virtual predefinida anuncia mais capacidades
  do que alguns jogos antigos esperam.
- **Painel de configuração:** o `dgVoodooCpl.exe` não vem com o client. Quem quiser a interface
  gráfica descarrega o pacote completo na [página do autor](https://dege.freeweb.hu/dgVoodoo2/) e
  copia o `dgVoodooCpl.exe` para a pasta do client.

**Os dois**

- **Ecrã preto ou crash:** desliga os overlays (Discord, Steam, MSI Afterburner/RivaTuner,
  gravadores de ecrã) e volta a testar. O autor do dgVoodoo2 indica que o MSI Afterburner pode
  bloquear o arranque com D3D12.
- **Antivírus a bloquear as DLLs:** confirma os SHA-256 no `wrappers\VERSOES.txt` e reporta.
  Alguns antivírus dão falsos positivos com o dgVoodoo2 (na 2.87.8 o autor indica 1 deteção em 66
  no VirusTotal). Não desligues o antivírus.

## Como reportar

Se fores tester, diz no relatório:

- que wrapper usaste (DXVK ou dgVoodoo2) ou se foi sem wrapper;
- a placa gráfica e a versão do driver;
- o que mudou em relação ao client sem wrapper (melhor, igual, pior, não arranca);
- no DXVK, junta os ficheiros `*.log` que ele cria na pasta do client.

## Versões e origem

O `wrappers\VERSOES.txt` do client tem as versões, as URLs de origem e os SHA-256 dos pacotes e de
cada ficheiro incluído. Os ficheiros vêm das fontes oficiais, sem alterações:

- **DXVK 3.2.1** (8 dez. 2026): `x32/d3d8.dll` e `x32/d3d9.dll` do `dxvk-3.2.1.tar.gz` das
  [releases do GitHub](https://github.com/doitsujin/dxvk/releases/tag/v3.2.1). O SHA-256 bate com o
  digest publicado pelo GitHub.
- **dgVoodoo2 2.87.8** (18 dez. 2026): `MS/x86/D3D8.dll`, `MS/x86/DDraw.dll`, o `dgVoodoo.conf` por
  omissão e os atalhos da documentação, do `dgVoodoo2_87_8.zip` da
  [página oficial do autor](https://dege.freeweb.hu/dgVoodoo2/). O SHA-256 bate com o do mesmo zip
  nas [releases do autor no GitHub](https://github.com/dege-diosg/dgVoodoo2/releases/tag/v2.87.8).

Para atualizar, troca os ficheiros em `wrappers\dxvk\` ou `wrappers\dgvoodoo2\` pelos da versão
nova (sempre os de 32 bits) e atualiza o `VERSOES.txt`.

## Licenças e créditos

Os wrappers não são feitos pelo projeto QuantumCore PT, e o projeto não tem ligação aos autores.

- **DXVK**: Copyright (c) 2017 Philip Rebohle, (c) 2019 Joshua Ashton, (c) 2019 Robin Kertels,
  (c) 2023 Jeffrey Ellison. [Licença zlib/libpng](https://github.com/doitsujin/dxvk/blob/v3.2.1/LICENSE),
  incluída no client em `wrappers\dxvk\LICENSE`. Inclui o [D8VK](https://github.com/AlpyneDreams/d8vk),
  integrado no DXVK desde a 2.4.
- **dgVoodoo2**: Copyright (c) 2013-2027 Dege. Gratuito, código fechado. Vai incluído ao abrigo dos
  [direitos de redistribuição do autor](https://dege.freeweb.hu/dgVoodoo2/ReadmeGeneral/), que
  permitem distribuir um jogo ou mod com componentes individuais do dgVoodoo sem alterações. Os
  mesmos termos proíbem incluí-lo em launchers ou frameworks de uso geral para várias aplicações,
  por isso só vai na pasta do client deste jogo.

## Fontes

Consultadas a 20 de dezembro de 2026.

- DXVK: [repositório e README](https://github.com/doitsujin/dxvk),
  [releases](https://github.com/doitsujin/dxvk/releases),
  [Driver support](https://github.com/doitsujin/dxvk/wiki/Driver-support),
  [D8VK](https://github.com/AlpyneDreams/d8vk).
- dgVoodoo2: [página oficial](https://dege.freeweb.hu/dgVoodoo2/),
  [readme geral](https://dege.freeweb.hu/dgVoodoo2/ReadmeGeneral/) (direitos de redistribuição,
  requisitos, problemas conhecidos),
  [readme DirectX](https://dege.freeweb.hu/dgVoodoo2/ReadmeDirectX/index.html),
  [releases no GitHub](https://github.com/dege-diosg/dgVoodoo2/releases).
