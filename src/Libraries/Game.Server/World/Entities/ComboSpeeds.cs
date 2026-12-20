using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.Types.Players;

namespace QuantumCore.Game.World.Entities;

/// <summary>
/// S2-04: the fastest combo step of each race and weapon, in ms, read at the start from the players' motions in the
/// game data, as the original's ani.cpp (s_ANI): the lowest DirectInputTime of the combo_01 to combo_08 motions of the
/// race and weapon (bow: attack), × 1000 and truncated; a motion that is missing, or has none or 0, counts 1000.
/// </summary>
internal sealed class ComboSpeeds : ILoadable
{
    /// <summary>
    /// Every entry when the data has no combo motions at all: the fastest step known (a ninja's dagger), so the
    /// pace check refuses no legit combo without its data (1000, the original's default, would)
    /// </summary>
    internal const int Unloaded = 400;

    private const int Races = 8; // EPlayerClassGendered, in the original's MAIN_RACE order
    private const int Weapons = 6; // SWORD, DAGGER, BOW, TWO_HANDED, BELL, FAN: the motions the original loads

    private static readonly string[] RaceFolders =
    [
        "pc/warrior", "pc/assassin", "pc/sura", "pc/shaman", "pc2/warrior", "pc2/assassin", "pc2/sura", "pc2/shaman",
    ];

    private static readonly string[] WeaponFolders =
        ["onehand_sword", "dualhand_sword", "bow", "twohand_sword", "bell", "fan"];

    private readonly IFileProvider _files;
    private readonly IStructuredFileProvider _structuredFiles;
    private readonly ILogger<ComboSpeeds> _logger;
    private readonly int[] _table = Enumerable.Repeat(Unloaded, Races * Weapons).ToArray();

    public ComboSpeeds(IFileProvider files, IStructuredFileProvider structuredFiles, ILogger<ComboSpeeds> logger)
    {
        _files = files;
        _structuredFiles = structuredFiles;
        _logger = logger;
    }

    public async Task LoadAsync(CancellationToken token = default)
    {
        var table = new int[Races * Weapons];
        var found = 0;
        for (var race = 0; race < Races; race++)
        {
            for (var weapon = 0; weapon < Weapons; weapon++)
            {
                var fastest = 1000;
                for (var combo = 1; combo <= 8; combo++)
                {
                    var path = weapon == (int)EWeaponType.BOW
                        ? $"{RaceFolders[race]}/bow/attack.msa"
                        : $"{RaceFolders[race]}/{WeaponFolders[weapon]}/combo_{combo:00}.msa";
                    if (!_files.GetFileInfo(path).Exists) continue;

                    found++;
                    var seconds = (await _structuredFiles.GetAsync(path)).GetFloatValue("DirectInputTime");
                    // the original's (int)(strtof(value) * 1000.0): a float, truncated
                    var ms = seconds is null ? 0 : (int)(seconds.Value * 1000.0);
                    fastest = Math.Min(fastest, ms <= 0 ? 1000 : ms);
                }

                table[race * Weapons + weapon] = fastest;
            }
        }

        if (found == 0)
        {
            _logger.LogWarning("No combo motions (pc/<race>/<weapon>/combo_XX.msa) in the game data: the attack " +
                               "speed check uses {Unloaded} ms for every race and weapon", Unloaded);
            return;
        }

        table.CopyTo(_table, 0);
        _logger.LogInformation("Loaded the combo speeds from {Count} motions", found);
    }

    /// <summary>
    /// The original's ani_attack_speed: a two-handed sword counts as a sword (the original's own rule), and a race
    /// or weapon without motions (arrow, mount spear) is 1000
    /// </summary>
    public int Fastest(EPlayerClassGendered race, EWeaponType weapon)
    {
        if (weapon == EWeaponType.TWO_HANDED) weapon = EWeaponType.SWORD;
        var row = (int)race;
        var column = (int)weapon;
        if ((uint)row >= Races || (uint)column >= Weapons) return 1000;
        return _table[row * Weapons + column];
    }
}
