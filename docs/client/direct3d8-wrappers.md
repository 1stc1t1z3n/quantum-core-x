# Direct3D 8 wrappers in the client (DXVK and dgVoodoo2)

Guide for players and testers who have graphics or screen problems with the client on
Windows 11: black screen, a window that does not open in full screen, wrong resolution, flickering,
FPS drops or crashes when switching windows.

The client uses Direct3D 8, an API from 2000 that Windows 11 still supports, but badly. A *wrapper*
is a DLL that sits next to the client's executable: the game keeps asking for Direct3D 8 and the
wrapper translates those requests to a modern API (Vulkan in DXVK; Direct3D 11 in dgVoodoo2).
It does not change the executable or the game files, and it is undone by deleting the DLLs.

The project's client ships both in the `wrappers\` folder, inside the client folder. **By default
none is active**: the client uses the original Windows Direct3D 8. This repository only has this
text; the DLLs come with the client and are not in the repository.

Information confirmed on the official pages on 20 December 2026.

## Which to choose

| | DXVK 3.2.1 | dgVoodoo2 2.87.8 |
|---|---|---|
| Translates to | Vulkan | Direct3D 11 |
| License | zlib (open source) | free, closed source |
| Requirement | card and driver with Vulkan 1.4 | card with Direct3D feature level 10.0 (11.0 recommended) |
| Try first if... | you have a recent card with updated drivers | the card is older or DXVK does not start |

Only one is active at a time: both use a `d3d8.dll` file.

## Enable and disable

In the client's `wrappers\` folder there are three scripts. Just double-click:

| Script | What it does |
|---|---|
| `ativar-dxvk.bat` | Copies DXVK's `d3d8.dll` and `d3d9.dll` (32-bit) to the client folder. |
| `ativar-dgvoodoo2.bat` | Copies dgVoodoo2's `D3D8.dll` and `DDraw.dll` (32-bit) and, if it does not exist yet, the default `dgVoodoo.conf`. |
| `desativar-wrappers.bat` | Deletes those files from the client folder and goes back to the original renderer. |

- Enabling one disables the other first.
- The scripts do not ask for administrator permissions and only use paths relative to the
  `wrappers\` folder, which must be inside the client folder.
- They only delete files that are byte-for-byte equal to those in the `wrappers\` folder. If the client folder
  has a different `d3d8.dll`, `d3d9.dll` or `DDraw.dll`, they do not touch it and warn.
- `dgVoodoo.conf` is only deleted if you have not changed it. If it stays, it has no effect without
  dgVoodoo2.

To confirm the wrapper is active:

- **DXVK:** create the environment variable `DXVK_HUD=fps,devinfo`. A panel with the FPS and the card
  name appears in the corner. Delete the variable after you confirm.
- **dgVoodoo2:** by default the dgVoodoo logo appears in the corner of the screen. To remove it, open
  the `dgVoodoo.conf` in the client folder with Notepad and, in the `[DirectX]` section, change
  `dgVoodooWatermark = true` to `dgVoodooWatermark = false`.

## If it does not work

In any case, `desativar-wrappers.bat` puts the game back as it was.

**DXVK**

- **The game does not open or closes right away:** DXVK 3.x requires Vulkan 1.4
  ([Driver support wiki](https://github.com/doitsujin/dxvk/wiki/Driver-support)). Update the card
  driver from the NVIDIA, AMD or Intel site. If it still fails, the card probably has no Vulkan 1.4
  (common with old Intel integrated graphics): use dgVoodoo2.
- **Small stutters in the first minutes:** DXVK compiles shaders as they appear and
  keeps them in a cache (`%LOCALAPPDATA%\dxvk`). It gets smoother afterwards.
- **Anti-cheat:** the DXVK README warns that touching the Direct3D DLLs can be treated as
  cheating in online games. The wrappers that come with the client are the ones supported by the project; do not
  assume other servers accept them.

**dgVoodoo2**

- **The logo does not appear and the game looks the same:** the wrapper did not take effect. The author explains that,
  on some systems, `d3d8.dll` or `ddraw.dll` are in the Windows registry's *KnownDLLs* list and
  the system always loads its own version. Do not touch the registry; report the case and use DXVK.
- **Direct3D 12:** by default dgVoodoo2 uses Direct3D 11 on x86/x64 PCs. Do not force D3D12 in
  `dgVoodoo.conf`; the author has known problems with D3D12 in 32-bit.
- **Rendering errors:** the author suggests choosing the virtual card *GeForce 9800 GT* (in the
  `[DirectX]` section, `VideoCard = geforce_9800_gt` instead of `internal3D`), because the default virtual card announces more capabilities
  than some old games expect.
- **Configuration panel:** `dgVoodooCpl.exe` does not come with the client. Whoever wants the graphical
  interface downloads the full package from the [author's page](https://dege.freeweb.hu/dgVoodoo2/) and
  copies `dgVoodooCpl.exe` to the client folder.

**Both**

- **Black screen or crash:** turn off the overlays (Discord, Steam, MSI Afterburner/RivaTuner,
  screen recorders) and test again. The dgVoodoo2 author says MSI Afterburner can
  block startup with D3D12.
- **Antivirus blocking the DLLs:** check the SHA-256 values in `wrappers\VERSOES.txt` and report.
  Some antivirus programs give false positives with dgVoodoo2 (for 2.87.8 the author reports 1 detection in 66
  on VirusTotal). Do not turn off the antivirus.

## How to report

If you are a tester, say in the report:

- which wrapper you used (DXVK or dgVoodoo2) or whether it was without a wrapper;
- the graphics card and the driver version;
- what changed compared to the client without a wrapper (better, same, worse, does not start);
- with DXVK, attach the `*.log` files it creates in the client folder.

## Versions and origin

The client's `wrappers\VERSOES.txt` has the versions, the source URLs and the SHA-256 values of the packages and of
each included file. The files come from the official sources, unchanged:

- **DXVK 3.2.1** (8 Dec 2026): `x32/d3d8.dll` and `x32/d3d9.dll` from `dxvk-3.2.1.tar.gz` of the
  [GitHub releases](https://github.com/doitsujin/dxvk/releases/tag/v3.2.1). The SHA-256 matches the
  digest published by GitHub.
- **dgVoodoo2 2.87.8** (18 Dec 2026): `MS/x86/D3D8.dll`, `MS/x86/DDraw.dll`, the default `dgVoodoo.conf`
  and the documentation shortcuts, from `dgVoodoo2_87_8.zip` on the
  [author's official page](https://dege.freeweb.hu/dgVoodoo2/). The SHA-256 matches that of the same zip
  in the [author's GitHub releases](https://github.com/dege-diosg/dgVoodoo2/releases/tag/v2.87.8).

To update, swap the files in `wrappers\dxvk\` or `wrappers\dgvoodoo2\` for those of the new
version (always the 32-bit ones) and update `VERSOES.txt`.

## Licenses and credits

The wrappers are not made by the QuantumCore PT project, and the project has no connection to the authors.

- **DXVK**: Copyright (c) 2017 Philip Rebohle, (c) 2019 Joshua Ashton, (c) 2019 Robin Kertels,
  (c) 2023 Jeffrey Ellison. [zlib/libpng license](https://github.com/doitsujin/dxvk/blob/v3.2.1/LICENSE),
  included in the client at `wrappers\dxvk\LICENSE`. It includes [D8VK](https://github.com/AlpyneDreams/d8vk),
  merged into DXVK since 2.4.
- **dgVoodoo2**: Copyright (c) 2013-2027 Dege. Free, closed source. It is included under the
  [author's redistribution rights](https://dege.freeweb.hu/dgVoodoo2/ReadmeGeneral/), which
  allow distributing a game or mod with individual dgVoodoo components unchanged. The
  same terms forbid including it in general-purpose launchers or frameworks for several applications,
  so it only goes in the client folder of this game.

## Sources

Consulted on 20 December 2026.

- DXVK: [repository and README](https://github.com/doitsujin/dxvk),
  [releases](https://github.com/doitsujin/dxvk/releases),
  [Driver support](https://github.com/doitsujin/dxvk/wiki/Driver-support),
  [D8VK](https://github.com/AlpyneDreams/d8vk).
- dgVoodoo2: [official page](https://dege.freeweb.hu/dgVoodoo2/),
  [general readme](https://dege.freeweb.hu/dgVoodoo2/ReadmeGeneral/) (redistribution rights,
  requirements, known problems),
  [DirectX readme](https://dege.freeweb.hu/dgVoodoo2/ReadmeDirectX/index.html),
  [releases on GitHub](https://github.com/dege-diosg/dgVoodoo2/releases).
