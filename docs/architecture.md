# Glacier.Bundle Architecture

`Glacier.Bundle` acts as an orchestration layer above `Glacier.Polaris`, `Glacier.Graph`, `Glacier.DocTree`, and `Glacier.Vector`, keeping each backend store independent while sharing pooled scratch memory during prompt assembly.

## 1. Component Overview

```mermaid
%%{init: {'theme': 'base', 'themeVariables': {
  'background': '#0f1014',
  'primaryColor': '#181a20',
  'primaryTextColor': '#e5e7eb',
  'primaryBorderColor': '#06b6d4',
  'lineColor': '#8b93a3',
  'secondaryColor': '#131419',
  'tertiaryColor': '#1e2028',
  'fontFamily': 'Inter, Segoe UI, sans-serif'
}}}%%
flowchart TD
    App["Caller Application"] --> Ctx["BundleContext\n(ConcurrentDictionary Registries + ConditionalWeakTable Wrappers)"]
    Ctx --> Polaris["Glacier.Polaris DataFrame"]
    Ctx --> Vector["Glacier.Vector / HnswVectorIndex"]
    Ctx --> Graph["Glacier.Graph / CsrGraphStore"]
    Ctx --> Doc["Glacier.DocTree DocNode"]
    Ctx --> Builders["BundleBuilder / CompactingBundleBuilder"]
    Builders --> Budget["TokenBudget & ITokenEstimator"]
    Builders --> Out["IBufferWriter&lt;char&gt; / String Output"]
```

## 2. Design Invariants

- **Non-Owning Thread-Safe Registry (`BundleContext`):** Stores live in `ConcurrentDictionary<string, ...>` maps and remain owned/disposed by the caller. Stateless search helpers (`GraphSearch`, `CsrGraphSearch`, `TreeSearch`) are memoized per store instance via `ConditionalWeakTable` so repeated builder calls avoid wrapper allocations without pinning collected stores.
- **Pooled Query Scratch Buffers:** `AppendHnswVectorContext` and `AppendCsrGraphTopology` rent working buffers from `ArrayPool<T>.Shared` instead of allocating managed arrays on every lookup.
- **Native AOT Compatibility:** Strong typing (`RegisterDataFrame`, `RegisterTabularData<T>`, `<IsAotCompatible>true</IsAotCompatible>`) eliminates runtime `dynamic` binding.
- **Grapheme-Safe Budgeting:** `HeuristicTokenEstimator.TruncateToTokens` and `TokenBudget.TruncateHeadTail` align truncation offsets to `System.Globalization.StringInfo` text elements and whitespace boundaries, preventing torn UTF-16 surrogates, `\r\n` splits, or broken multi-codepoint sequences.
- **Zero-String Streaming (`WriteTo`):** `CompactingBundleBuilder.WriteTo(IBufferWriter<char>)` writes formatted headers, table slices, and sections directly into caller-provided `IBufferWriter<char>` spans.
