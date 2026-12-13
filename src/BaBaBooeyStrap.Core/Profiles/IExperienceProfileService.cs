using BaBaBooeyStrap.Core.Models;

namespace BaBaBooeyStrap.Core.Profiles;

public interface IExperienceProfileService
{
    ExperienceProfile? ResolveForPlace(long placeId, long? universeId = null);

    Task<AppliedProfileScope> ApplyPreLaunchAsync(ExperienceProfile profile, CancellationToken ct = default);
}
