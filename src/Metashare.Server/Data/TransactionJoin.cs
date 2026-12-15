using System.Data.Common;
using Microsoft.EntityFrameworkCore.Storage;

namespace Metashare.Server.Data;

/// <summary>
/// Lets a write service run inside a transaction its caller already opened. The Contribution API opens one around a
/// write so that the idempotency receipt commits together with the effect (decision record 0022); the services keep
/// their own transaction handling unchanged. Without an outer transaction a new one starts as before. Inside one, the
/// service gets a savepoint: committing releases it, and disposing without a commit rolls back to it, so a service
/// that recovers from a failed statement, such as a unique violation of a concurrent writer, still sees a usable
/// transaction. The outer transaction alone decides what commits.
/// </summary>
public static class TransactionJoin
{
    private static long _savepoints;

    public static async Task<IDbContextTransaction> BeginOrJoinTransactionAsync(this MetashareDbContext db, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is not { } outer)
        {
            return await db.Database.BeginTransactionAsync(cancellationToken);
        }
        var name = "joined_" + Interlocked.Increment(ref _savepoints).ToString(System.Globalization.CultureInfo.InvariantCulture);
        await outer.CreateSavepointAsync(name, cancellationToken);
        return new SavepointTransaction(outer, name);
    }

    /// <summary>A savepoint in the outer transaction that behaves like a transaction of its own for the service.</summary>
    private sealed class SavepointTransaction(IDbContextTransaction outer, string name) : IDbContextTransaction
    {
        private bool _completed;

        public Guid TransactionId => outer.TransactionId;

        public bool SupportsSavepoints => true;

        public void Commit()
        {
            outer.ReleaseSavepoint(name);
            _completed = true;
        }

        public async Task CommitAsync(CancellationToken cancellationToken = default)
        {
            await outer.ReleaseSavepointAsync(name, cancellationToken);
            _completed = true;
        }

        public void Rollback()
        {
            outer.RollbackToSavepoint(name);
            _completed = true;
        }

        public async Task RollbackAsync(CancellationToken cancellationToken = default)
        {
            await outer.RollbackToSavepointAsync(name, cancellationToken);
            _completed = true;
        }

        public void CreateSavepoint(string savepoint) => outer.CreateSavepoint(savepoint);

        public Task CreateSavepointAsync(string savepoint, CancellationToken cancellationToken = default) => outer.CreateSavepointAsync(savepoint, cancellationToken);

        public void RollbackToSavepoint(string savepoint) => outer.RollbackToSavepoint(savepoint);

        public Task RollbackToSavepointAsync(string savepoint, CancellationToken cancellationToken = default) =>
            outer.RollbackToSavepointAsync(savepoint, cancellationToken);

        public void ReleaseSavepoint(string savepoint) => outer.ReleaseSavepoint(savepoint);

        public Task ReleaseSavepointAsync(string savepoint, CancellationToken cancellationToken = default) =>
            outer.ReleaseSavepointAsync(savepoint, cancellationToken);

        public void Dispose()
        {
            if (!_completed)
            {
                _completed = true;
                try
                {
                    outer.RollbackToSavepoint(name);
                }
                catch (DbException)
                {
                    // The outer transaction failed as a whole; its owner rolls it back.
                }
                catch (InvalidOperationException)
                {
                    // The outer transaction already ended.
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (!_completed)
            {
                _completed = true;
                try
                {
                    await outer.RollbackToSavepointAsync(name, CancellationToken.None);
                }
                catch (DbException)
                {
                    // The outer transaction failed as a whole; its owner rolls it back.
                }
                catch (InvalidOperationException)
                {
                    // The outer transaction already ended.
                }
            }
        }
    }
}
