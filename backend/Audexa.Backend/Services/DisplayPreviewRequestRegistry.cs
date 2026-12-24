using Audexa.Backend.DTOs;
using System.Collections.Concurrent;

namespace Audexa.Backend.Services;

/// <summary>Correlates on-demand preview requests with responses from authenticated Media Agents.</summary>
public sealed class DisplayPreviewRequestRegistry
{
    private sealed record PendingRequest(
        Guid HostId,
        TaskCompletionSource<IReadOnlyCollection<DisplayPreviewResultDto>> Completion);

    private readonly ConcurrentDictionary<Guid, PendingRequest> _pending = new();

    public Task<IReadOnlyCollection<DisplayPreviewResultDto>> WaitAsync(
        Guid requestId, Guid hostId, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<IReadOnlyCollection<DisplayPreviewResultDto>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pending.TryAdd(requestId, new PendingRequest(hostId, completion)))
            throw new InvalidOperationException("Duplicate display preview request ID.");
        return WaitAndRemoveAsync(requestId, completion.Task, cancellationToken);
    }

    public bool Complete(
        Guid requestId, Guid hostId, IReadOnlyCollection<DisplayPreviewResultDto> results)
    {
        if (!_pending.TryGetValue(requestId, out var pending) || pending.HostId != hostId)
            return false;
        return pending.Completion.TrySetResult(results);
    }

    private async Task<IReadOnlyCollection<DisplayPreviewResultDto>> WaitAndRemoveAsync(
        Guid requestId,
        Task<IReadOnlyCollection<DisplayPreviewResultDto>> task,
        CancellationToken cancellationToken)
    {
        try { return await task.WaitAsync(cancellationToken); }
        finally { _pending.TryRemove(requestId, out _); }
    }
}
