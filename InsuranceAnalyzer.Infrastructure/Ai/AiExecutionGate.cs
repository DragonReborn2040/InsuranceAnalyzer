using System.Collections.Concurrent;

namespace InsuranceAnalyzer.Infrastructure.Ai;

// Singleton in DI. Never wait/queue an extraction behind another request.
public sealed class AiExecutionGate
{
    private readonly ConcurrentDictionary<int, byte> active = new();

    internal bool TryEnter(int documentId) => active.TryAdd(documentId, 0);
    internal void Exit(int documentId) => active.TryRemove(documentId, out _);
}
