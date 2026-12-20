# Wrappers de Direct3D 8 para o client (DXVK e dgVoodoo2)

Guia para jogadores e testers que tenham problemas de gráficos ou de ecrã com o client original
no Windows 11: ecrã preto, janela que não abre em ecrã inteiro, resolução errada, cintilação,
quebras de FPS ou crashes ao trocar de janela.

O client usa Direct3D 8, uma API de 2000 que o Windows 11 ainda suporta, mas mal. Um *wrapper*
é uma DLL que se põe ao lado do executável do client: o jogo continua a pedir Direct3D 8 e o
wrapper traduz esses pedidos para uma API moderna (Vulkan no DXVK; Direct3D 11/12 no dgVoodoo2).
Não altera o executável nem os ficheiros do jogo, e desfaz-se apagando as DLLs.

> **O projeto não distribui estes ficheiros.** Nem o repositório nem o launcher incluem DLLs do
> DXVK ou do dgVoodoo2. Cada jogador descarrega-os da fonte oficial indicada abaixo. Desconfia de
> "packs" com estas DLLs já incluídas noutros sites ou fóruns.

Informação confirmada nas páginas oficiais a 20 de dezembro de 2026.

## Qual escolher

| | DXVK | dgVoodoo2 |
|---|---|---|
| Traduz para | Vulkan | Direct3D 11 ou 12 |
| Licença | zlib (código aberto) | gratuito, código fechado |
| Requisito | placa e driver com Vulkan 1.4 (DXVK 3.x) | placa com Direct3D feature level 10.0 (recomendado 11.0) |
| Configuração | ficheiro `dxvk.conf` opcional | programa `dgVoodooCpl.exe` |
| Experimenta primeiro se... | tens uma placa recente com drivers atualizados | a placa é mais antiga ou o DXVK não arranca |

Usa **só um de cada vez**. Os dois usam um ficheiro `d3d8.dll`, por isso um substitui o outro.

Antes de começar, faz uma cópia da pasta do client (ou pelo menos anota que ficheiros já lá
estavam), para saberes o que apagar se quiseres voltar atrás.

## DXVK

**O que é:** implementação de Direct3D 8/9/10/11 sobre Vulkan, feita sobretudo para Linux (Wine e
Proton), mas que também funciona no Windows. Desde a versão 2.4 (julho de 2024) inclui o D8VK, a
parte que trata do Direct3D 8. Licença zlib.

**Onde descarregar:** só nas releases do GitHub do projeto,
<https://github.com/doitsujin/dxvk/releases>. A versão mais recente a 20 dez. 2026 é a
**3.2.1** (8 dez. 2026), num ficheiro `dxvk-3.2.1.tar.gz`. O Windows 11 abre ficheiros `.tar.gz`
no Explorador; em versões mais antigas usa o 7-Zip.

**Instalação:**

1. Abre o arquivo e entra na pasta **`x32`** (o client é de 32 bits; a pasta `x64` não serve).
2. Copia **`d3d8.dll`** e **`d3d9.dll`** para a pasta do client, ao lado do executável com que
   abres o jogo. O README oficial indica que o Direct3D 8 precisa das duas.
3. Não copies nada para `C:\Windows\System32` nem `SysWOW64`.
4. Abre o jogo. Para confirmar que o DXVK está ativo, cria a variável de ambiente
   `DXVK_HUD=fps,devinfo`: aparece no canto um painel com o FPS e o nome da placa. Apaga a variável
   depois de confirmares.

**Desfazer:** apaga `d3d8.dll` e `d3d9.dll` da pasta do client. Podes apagar também os ficheiros
`*.log` que o DXVK cria na mesma pasta e a cache de shaders em `%LOCALAPPDATA%\dxvk`.

**Problemas conhecidos:**

- **Vulkan 1.4 obrigatório.** O DXVK 3.x exige Vulkan 1.4
  ([wiki Driver support](https://github.com/doitsujin/dxvk/wiki/Driver-support)). Atualiza o driver
  da placa no site da NVIDIA, AMD ou Intel. Se o jogo não arrancar ou fechar logo com o DXVK, o mais
  provável é a placa ou o driver não terem Vulkan 1.4: experimenta o dgVoodoo2.
- **Gráficos integrados antigos** (Intel HD mais velhas) muitas vezes não têm Vulkan suficiente.
  Nesse caso usa o dgVoodoo2.
- **Primeiros minutos com pequenos soluços:** o DXVK compila shaders à medida que aparecem. Fica
  mais fluido depois de os ter em cache.
- **Overlays** (Discord, Steam, MSI Afterburner/RivaTuner, gravadores de ecrã): se o jogo fechar ou
  aparecer com ecrã preto, desliga os overlays e volta a testar.
- **Anti-cheat:** o README do DXVK avisa que mexer nas DLLs do Direct3D em jogos online pode ser
  tratado como batota noutros jogos e servidores. Este guia vale para o client do QuantumCore PT;
  não assumas que vale para outros servidores.
- **Antivírus:** se o antivírus bloquear as DLLs, confirma que as tiraste do GitHub oficial. Não
  desligues o antivírus; diz-nos no canal de testes.

## dgVoodoo2

**O que é:** implementação de Glide e de DirectX antigo (DirectDraw, Direct3D 1–7, Direct3D 8.1 e
Direct3D 9) sobre Direct3D 11/12. É gratuito e de código fechado, feito por um único autor (Dege).
Funciona com placas mais antigas do que o DXVK e tem um painel gráfico para forçar resolução,
modo janela, anti-aliasing e outras opções.

**Onde descarregar:** na página oficial do autor, <https://dege.freeweb.hu/dgVoodoo2/> (secção
*Downloads*), ou nas releases do GitHub do autor,
<https://github.com/dege-diosg/dgVoodoo2/releases>. A versão estável mais recente a 20 dez. 2026 é
a **2.87.8** (18 dez. 2026), ficheiro `dgVoodoo2_87_8.zip`. Usa o pacote normal ("for regular
usage"); os pacotes `_dbg` e `_dev64` são para programadores.

**Instalação:**

1. Abre o zip. Dentro da pasta **`MS`**, entra em **`x86`** (32 bits, porque o client é de 32
   bits, independentemente de o Windows ser de 64 bits).
2. Copia **`D3D8.dll`** para a pasta do client, ao lado do executável. O autor recomenda copiar
   também **`DDraw.dll`**, porque muitos jogos D3D8 usam DirectDraw para os vídeos. `D3D9.dll`
   não faz falta ao client, que só usa Direct3D 8.
3. Copia **`dgVoodooCpl.exe`** (fica fora da pasta `MS`) para a mesma pasta. Desde a 2.86.3 o
   painel só existe em 64 bits, o que serve num Windows 11 de 64 bits. Se a estrutura do zip
   mudar numa versão futura, a regra é a mesma: as DLLs são sempre as de 32 bits (x86).
4. **Nunca** copies estas DLLs para `C:\Windows\System32` nem `SysWOW64`. O próprio autor avisa
   que é para usar sempre uma instalação local, por jogo.
5. Abre o `dgVoodooCpl.exe` a partir da pasta do client. Ele deteta essa pasta e grava aí um
   `dgVoodoo.conf` quando carregas em **OK**. As opções úteis estão no separador *DirectX*:
   resolução, *Windowed* / *Full screen*, anti-aliasing (MSAA) e a opção **dgVoodoo Watermark**,
   que mostra o logótipo do dgVoodoo no canto para confirmares que está a ser usado. Desliga-a
   depois de confirmares.

**Desfazer:** apaga `D3D8.dll`, `DDraw.dll` (se a copiaste), `dgVoodooCpl.exe` e `dgVoodoo.conf`
da pasta do client.

**Problemas conhecidos:**

- **O wrapper não entra em ação** (não aparece a marca de água e o jogo comporta-se como antes): o
  autor explica que, em alguns sistemas, `d3d8.dll` ou `ddraw.dll` estão na lista *KnownDLLs* do
  registo do Windows e o sistema carrega sempre a versão dele. Não mexas no registo para testar;
  reporta o caso e passa ao DXVK.
- **Direct3D 12:** por omissão o dgVoodoo2 usa Direct3D 11 em PCs x86/x64. Não forces D3D12; o
  autor tem problemas conhecidos com D3D12 em 32 bits, incluindo crashes numa RTX 5060 Ti.
- **Overlays:** o autor indica que o MSI Afterburner pode bloquear o arranque com D3D12. Se o jogo
  não abrir, fecha o Afterburner/RivaTuner e outros overlays e volta a testar.
- **Erros de renderização:** o autor sugere escolher a placa virtual *GeForce 9800 GT* no separador
  *DirectX* (com a VRAM adequada), porque a placa virtual predefinida anuncia mais capacidades do
  que alguns jogos antigos esperam.
- **Antivírus:** alguns antivírus dão falsos positivos com o dgVoodoo2 (na 2.87.8 o autor indica
  1 deteção em 66 no VirusTotal). Descarrega só das fontes oficiais acima. Não desligues o
  antivírus; reporta o caso.
- **Redistribuição:** os termos do autor permitem incluir ficheiros do dgVoodoo2 num jogo ou mod,
  mas proíbem incluí-lo em launchers para uso geral. Mesmo assim, o projeto optou por não o
  distribuir: cada jogador descarrega-o.

## Como reportar

Se fores tester, diz no relatório:

- que wrapper e que versão usaste (por exemplo "DXVK 3.2.1" ou "dgVoodoo2 2.87.8");
- a placa gráfica e a versão do driver;
- o que mudou em relação ao client sem wrapper (melhor, igual, pior, não arranca);
- no DXVK, junta os ficheiros `*.log` que ele cria na pasta do client.

## Fontes

Consultadas a 20 de dezembro de 2026.

- DXVK: [repositório e README](https://github.com/doitsujin/dxvk),
  [releases](https://github.com/doitsujin/dxvk/releases),
  [Driver support](https://github.com/doitsujin/dxvk/wiki/Driver-support),
  [D8VK](https://github.com/AlpyneDreams/d8vk) (integrado no DXVK 2.4).
- dgVoodoo2: [página oficial](https://dege.freeweb.hu/dgVoodoo2/),
  [readme geral](https://dege.freeweb.hu/dgVoodoo2/ReadmeGeneral/) (direitos de redistribuição,
  requisitos, problemas conhecidos),
  [readme DirectX](https://dege.freeweb.hu/dgVoodoo2/ReadmeDirectX/index.html),
  [releases no GitHub](https://github.com/dege-diosg/dgVoodoo2/releases).
