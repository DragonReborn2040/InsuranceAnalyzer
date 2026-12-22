using System.Collections.Concurrent;

namespace InsuranceAnalyzer.Infrastructure.Ai;

// Singleton in DI. Excludes concurrent execution and deletion of the same
// document within this process. No wait/queue or cross-process guarantee.
public sealed class AiExecutionGate
{
    private readonly ConcurrentDictionary<int, byte> active = new();

    internal bool TryEnter(int documentId) => active.TryAdd(documentId, 0);
    internal void Exit(int documentId) => active.TryRemove(documentId, out _);
}
