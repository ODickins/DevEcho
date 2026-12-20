using System.Diagnostics.CodeAnalysis;

namespace DevEcho.Server.Processing;

public sealed class ProcessorRegistry(IEnumerable<IProcessor> processors)
{
    private readonly Dictionary<string, IProcessor> _byType =
        processors.ToDictionary(p => p.Type, StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<IProcessor> All => _byType.Values;

    public bool TryGet(string type, [MaybeNullWhen(false)] out IProcessor processor) => _byType.TryGetValue(type, out processor);
}
