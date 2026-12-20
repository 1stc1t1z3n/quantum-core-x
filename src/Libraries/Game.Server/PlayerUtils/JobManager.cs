using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Game.Types.Players;

namespace QuantumCore.Game.PlayerUtils;

public class JobManager : IJobManager
{
    private readonly List<Job> _jobs = new();

    public JobManager(ILogger<JobManager> logger, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var jobs = configuration.GetSection("job").Get<Job[]>();

        if (jobs is null || jobs.Length == 0)
        {
            logger.LogWarning("No jobs found. This may cause issues later on");
            return;
        }

        // One entry per job without gender, indexed by EPlayerClass
        var jobCount = Enum.GetValues<EPlayerClass>().Length;
        if (jobs.Length != jobCount)
        {
            throw new InvalidOperationException(
                $"Configuration section 'job' has {jobs.Length} entries, expected {jobCount} " +
                "(warrior, ninja, sura, shaman; both genders share one entry)");
        }

        _jobs.AddRange(jobs);
    }

    public Job Get(EPlayerClassGendered playerClass)
    {
        var job = (int)playerClass.GetClass();
        if (job >= _jobs.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(playerClass),
                $"No job configured for player class {playerClass}");
        }

        return _jobs[job];
    }
}