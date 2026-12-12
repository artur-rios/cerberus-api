using ArturRios.Cerberus.Domain.Access;
using ArturRios.Cerberus.Domain.Protection;
using ArturRios.Cerberus.Domain.Trash;
using ArturRios.Cerberus.Shared.Configuration;
using ArturRios.Mediator.Query.Interfaces;
using ArturRios.Output;
namespace ArturRios.Cerberus.Query.Trash;

public sealed class ListTrashHandler(ITrashListStore store, CerberusOptions options, TrashListCursor cursors)
    : IQueryHandlerAsync<ListTrashQuery, TrashListOutput>
{
    public async Task<DataOutput<TrashListOutput?>> HandleAsync(ListTrashQuery query, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var output = DataOutput<TrashListOutput?>.New;
        if (query.Actor == Guid.Empty)
        {
            return output.WithError("authentication_required");
        }

        if (query.Access is null)
        {
            return output.WithError("vault_access_required");
        }

        if (!OpaqueAccessHandle.TryHash(query.Access, out var verifier))
        {
            return output.WithError("validation_failed");
        }

        var size = query.RequestedPageSize ?? Math.Min(50, options.MaxPageSize);
        if (size <= 0 || size > options.MaxPageSize)
        {
            return output.WithError("validation_failed");
        }

        long after = 0;
        long? boundary = null;
        if (query.Cursor is not null)
        {
            if (!cursors.TryDecode(query.Cursor, out var cursor) || cursor!.Actor != query.Actor
                || cursor.AccessVerifier != verifier || cursor.PageSize != size)
            {
                return output.WithError("validation_failed");
            }

            after = cursor.After;
            boundary = cursor.Boundary;
        }
        var result = await store.ListAsync(new TrashListRequest(query.Actor, verifier, size, after, boundary), cancellationToken);
        if (result?.Error is not null)
        {
            return output.WithError(result.Data is not null ? "persistence_unavailable" : TrashListMessages.SafeError(result.Error));
        }

        var page = result?.Data;
        if (page?.Items is null || page.Items.Count > size || page.Boundary < after || page.Boundary > ProtocolBinary.MaxInteger
            || boundary is not null && page.Boundary != boundary || page.HasMore && page.Items.Count != size)
        {
            return output.WithError("persistence_unavailable");
        }

        var items = new List<TrashListItem>();
        var ids = new HashSet<(string, Guid)>();
        var operations = new HashSet<Guid>();
        var previous = after;
        foreach (var row in page.Items)
        {
            if (!TrashProjection.TryRead(row, query.Actor, out var item) || !ids.Add((row.Kind, item!.ResourceId)) || !operations.Add(row.OperationId)
                || row.Position <= previous || row.Position > page.Boundary)
            {
                return output.WithError("persistence_unavailable");
            }

            items.Add(item);
            previous = row.Position;
        }
        if (page.HasMore && previous >= page.Boundary)
        {
            return output.WithError("persistence_unavailable");
        }

        var next = page.HasMore ? cursors.Encode(new TrashListContinuation(query.Actor, verifier, size, previous, page.Boundary)) : null;
        return output.WithData(new TrashListOutput(items, next)).WithMessage("trash_found");
    }
}
