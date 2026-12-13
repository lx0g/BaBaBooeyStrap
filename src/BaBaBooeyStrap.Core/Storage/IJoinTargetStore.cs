using BaBaBooeyStrap.Core.Models;

namespace BaBaBooeyStrap.Core.Storage;

public interface IJoinTargetStore
{
    string FilePath { get; }
    IReadOnlyList<SavedJoinTarget> LoadAll();
    void SaveAll(IEnumerable<SavedJoinTarget> targets);
    void Upsert(SavedJoinTarget target);
    bool Delete(Guid id);

    Task<IReadOnlyList<SavedJoinTarget>> LoadAllAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(LoadAll());
    }

    Task SaveAllAsync(IEnumerable<SavedJoinTarget> targets, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        SaveAll(targets);
        return Task.CompletedTask;
    }

    Task UpsertAsync(SavedJoinTarget target, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Upsert(target);
        return Task.CompletedTask;
    }

    Task<bool> DeleteAsync(Guid id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(Delete(id));
    }
}
