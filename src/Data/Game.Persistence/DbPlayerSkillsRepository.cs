using Microsoft.EntityFrameworkCore;
using QuantumCore.API.Game.Skills;
using QuantumCore.Game.Persistence.Entities;
using QuantumCore.Game.Persistence.Extensions;

namespace QuantumCore.Game.Persistence;

public class DbPlayerSkillsRepository : IDbPlayerSkillsRepository
{
    private readonly GameDbContext _db;

    public DbPlayerSkillsRepository(GameDbContext db)
    {
        _db = db;
    }

    public async Task<Skill?> GetPlayerSkillAsync(uint playerId, uint skillId)
    {
        return await _db.PlayerSkills
            .AsNoTracking()
            .Where(x => x.PlayerId == playerId && x.SkillId == skillId)
            .SelectPlayerSkill()
            .FirstOrDefaultAsync();
    }

    public async Task<ICollection<Skill>> GetPlayerSkillsAsync(uint playerId)
    {
        return await _db.PlayerSkills
            .AsNoTracking()
            .Where(x => x.PlayerId == playerId)
            .SelectPlayerSkill()
            .ToArrayAsync();
    }
}