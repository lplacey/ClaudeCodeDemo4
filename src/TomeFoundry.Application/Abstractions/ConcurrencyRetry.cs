using Microsoft.EntityFrameworkCore;

namespace TomeFoundry.Application.Abstractions;

/// <summary>
/// For rows edited from more than one place at once (a profile's fields and its notes autosave, for example): when a
/// save collides with another, the row is reloaded and only this change is applied again, so neither edit is lost.
/// </summary>
internal static class ConcurrencyRetry
{
    private const int Attempts = 3;

    public static async Task SaveAsync<TEntity>(IAppDbContext db, TEntity entity, Action<TEntity> apply, CancellationToken cancellationToken)
        where TEntity : class
    {
        apply(entity);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (DbUpdateConcurrencyException) when (attempt < Attempts)
            {
                var entry = db.Entry(entity);
                await entry.ReloadAsync(cancellationToken);
                if (entry.State == EntityState.Detached)
                {
                    throw new NotFoundException("The item was deleted.");
                }

                apply(entity);
            }
            catch (DbUpdateConcurrencyException)
            {
                throw new ConcurrencyException("This item is being changed somewhere else. Try again.");
            }
        }
    }
}
