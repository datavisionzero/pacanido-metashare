using System.Data;
using Metashare.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Access;

/// <summary>After authentication and quota accounting, evaluate all reads against one immutable view.</summary>
public sealed class ReadSnapshotFilter(MetashareDbContext db) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var ct = context.HttpContext.RequestAborted;
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await db.ExecuteAsync("SET TRANSACTION READ ONLY", ct);
        return await next(context);
    }
}
