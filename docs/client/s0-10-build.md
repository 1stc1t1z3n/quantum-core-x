# S0-10: compilar o client (fase 1)

Data: 20 dez. 2026 · Autor: `client-engineer`

O source do client (Ulthar SF v2) deriva do código vazado, por isso vive num workspace local privado,
fora deste repositório e sem remoto (regra 9). Esta nota só regista o resultado; não tem código nem
trechos do source.

## Resultado

**Ainda não compilou: a máquina de desenvolvimento não tem compilador de C++ da Microsoft.**
Não há Visual Studio nem Build Tools (nem `vswhere`), nem Windows SDK. O único MSBuild é o do .NET SDK,
que não compila projetos C++. O GCC/MinGW instalado não serve, porque as bibliotecas pré-compiladas do
client foram feitas com MSVC.

A solução já está no toolset **v143** (Visual Studio 2022), Win32, com todas as dependências de
terceiros incluídas no próprio source (Direct3D 8 e D3DX8, Python 2.7, Crypto++, Granny 2, Miles,
SpeedTree, DevIL, libjpeg, LZO). **Não precisa** de DirectX SDK (June 2010), MFC, ATL, nem dos
toolsets v100/v120/v141.

## O que falta instalar

Precisa de elevação (UAC), por isso fica para o dono do projeto:

```
winget install --id Microsoft.VisualStudio.2022.BuildTools --override "--passive --wait --add Microsoft.VisualStudio.Workload.VCTools --add Microsoft.VisualStudio.Component.VC.Tools.x86.x64 --add Microsoft.VisualStudio.Component.Windows11SDK.26100"
```

- `Microsoft.VisualStudio.Workload.VCTools` (Desktop development with C++)
- `Microsoft.VisualStudio.Component.VC.Tools.x86.x64` (MSVC v143)
- `Microsoft.VisualStudio.Component.Windows11SDK.26100` (Windows SDK)

O VS 2026 Build Tools também serve, compilando com o toolset v145 (retarget).

## Próximos passos

1. Instalar o acima e compilar em Release Win32 (`msbuild /m:2`); registar os erros no workspace privado.
2. Pôr o exe na pasta do client original e apontá-lo para o nosso auth. O IP e a porta não estão no
   C++: vêm de um script Python do client, que no build Release pode ser substituído por um ficheiro
   solto, sem reempacotar.
3. Plano de modernização (D3D9, Python 3, x64, CMake + vcpkg) escrito no workspace privado. Em
   resumo: CMake + vcpkg primeiro (M), depois D3D9 (L); Python 3 e x64 são L a XL. O x64 fica bloqueado
   pelas bibliotecas fechadas de 32 bits (Granny, Miles, SpeedTree).
