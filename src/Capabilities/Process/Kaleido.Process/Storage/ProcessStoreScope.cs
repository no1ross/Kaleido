namespace Kaleido.Process.Storage;

/// <summary>The exact processor and version whose ended process state a store may purge.</summary>
/// <param name="ProcessorName">The owning service name.</param>
/// <param name="ProcessorVersion">The exact version, or null for legacy unversioned state.</param>
[ExcludeFromCodeCoverage]
public readonly record struct ProcessStoreScope(string ProcessorName, string? ProcessorVersion);
