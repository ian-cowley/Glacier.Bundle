![Glacier.Bundle Banner](assets/banner.jpg)

# Glacier.Bundle

[![License: MIT](https://img.shields.io/badge/License-MIT-0891b2.svg)](LICENSE)
[![.NET 10+](https://img.shields.io/badge/.NET-10%2B-512bd4.svg)](https://dotnet.microsoft.com/)
[![Native AOT](https://img.shields.io/badge/Native%20AOT-Ready-brightgreen.svg)](https://learn.microsoft.com/dotnet/core/deploying/native-aot/)
[![NuGet](https://img.shields.io/nuget/v/Glacier.Bundle.svg)](https://www.nuget.org/packages/Glacier.Bundle/)
[![Website](https://img.shields.io/badge/Website-glaciersoftware.dev-06b6d4.svg)](https://glaciersoftware.dev/)
[![Glacier Ecosystem](https://img.shields.io/badge/Glacier-Ecosystem-06b6d4.svg)](https://github.com/ian-cowley/Glacier.Ecosystem)

`Glacier.Bundle` is a prompt-assembly and token-budgeting library for `.NET 10+`. It gives AI pipelines a single `BundleContext` registry to query across `Glacier.Polaris` tables, `Glacier.Vector` indices, `Glacier.Graph` networks, and `Glacier.DocTree` Markdown trees into one compact prompt frame.

Under the hood, `BundleContext` keeps backend stores independent and non-owning inside `ConcurrentDictionary` registries while memoizing search wrappers via `ConditionalWeakTable`. Query builders rent scratch buffers from `ArrayPool<T>.Shared`, enforce `TokenBudget` ceilings with per-section compaction (`StrictPrune`, `HeadTailTruncate`, `ProportionalDecay`), truncate along `StringInfo` grapheme boundaries without splitting surrogate pairs, and stream straight to `IBufferWriter<char>` under `<IsAotCompatible>true</IsAotCompatible>`.

![Glacier.Bundle Overview](assets/overview.jpg)

## Quick Start

```powershell
dotnet add package Glacier.Bundle
```

Register context sources and assemble a token-budgeted bundle into an `ArrayBufferWriter<char>`:

```csharp
using System.Buffers;
using Glacier.Bundle.Budgeting;
using Glacier.Bundle.Core;

var context = new BundleContext();
// Register Polaris DataFrames, GraphStore/CsrGraphStore, DocNode trees, and Vector/Hnsw indices.

var budget = new TokenBudget(totalBudget: 512, defaultStrategy: CompactionStrategy.ProportionalDecay);
var builder = new CompactingBundleBuilder(budget, context)
    .BeginBundle("Customer Escalation", priority: int.MaxValue)
    .AddSection("Summary", priority: 100, content: "Enterprise SLA escalation context.", isFixed: true);

var writer = new ArrayBufferWriter<char>();
builder.WriteTo(writer);
```

## Capabilities & Highlights

- **Non-Owning Multi-Store Registry (`BundleContext`):** Bind named keys to `DataFrame`, typed tabular records (`RegisterTabularData<T>`), `GraphStore`, `CsrGraphStore`, `DocNode`, `VectorIndex`, and `HnswVectorIndex` inside one thread-safe lookup table.
- **Fluent Prompt Assembly (`BundleBuilder`):** Chain `AppendTabularRow`, `AppendDataFrame`, `AppendGraphTopology`, `AppendCsrGraphTopology`, `AppendDocumentTreeSection`, `AppendVectorContext`, and `AppendHnswVectorContext` into structured sections.
- **Hard Token Budgets (`CompactingBundleBuilder` & `TokenBudget`):** Reserve header/footer tokens upfront, override compaction strategies per section, and write formatted output directly to `IBufferWriter<char>` with zero intermediate string concatenation.
- **Grapheme-Safe Truncation (`HeuristicTokenEstimator`):** Estimate token counts or plug in a custom `ITokenEstimator`, truncating text cleanly at `StringInfo` grapheme and word boundaries.

## Go Deeper

- [Getting Started Tutorial](docs/tutorials/01_getting_started.md) — Build your first token-budgeted bundle in 5 minutes
- [User Manual](docs/manual.md) — Complete API reference for `BundleContext`, `BundleBuilder`, `CompactingBundleBuilder`, and `TokenBudget`
- [Architecture](docs/architecture.md) — Thread-safe registries, `ConditionalWeakTable` wrappers, pooled buffers, and grapheme safety
- [Benchmarks](docs/benchmarks.md) — Measured `CompactingBundleBuilder.WriteTo`, `HeuristicTokenEstimator`, and 4-engine synthesis latencies
- [Sample Demo](samples/Glacier.Bundle.Demo/Program.cs) · [Changelog](CHANGELOG.md)

## Part of the Glacier Ecosystem

`Glacier.Bundle` is the prompt compiler tying retrieval engines together inside the **[Glacier Ecosystem](https://github.com/ian-cowley/Glacier.Ecosystem)**:

- [Glacier.Polaris](https://github.com/ian-cowley/Glacier.Polaris) — Columnar `DataFrame` tables formatted by `AppendDataFrame`
- [Glacier.Vector](https://github.com/ian-cowley/Glacier.Vector) — Exact and HNSW similarity hits formatted by `AppendHnswVectorContext`
- [Glacier.Graph](https://github.com/ian-cowley/Glacier.Graph) — Forward-Star and CSR neighborhoods formatted by `AppendCsrGraphTopology`
- [Glacier.DocTree](https://github.com/ian-cowley/Glacier.DocTree) — Heading-aware Markdown sections formatted by `AppendDocumentTreeSection`
- [Glacier.MemEx](https://github.com/ian-cowley/Glacier.MemEx) — Episodic memory engine sharing `ITokenEstimator` and `TokenBudget`

## Credits & Support

Created by **Ian Cowley** — **[Glacier Software](https://glaciersoftware.dev/)** · Developed with Antigravity (Google DeepMind) and Claude · [MIT License](LICENSE)

- **Website & Docs:** [glaciersoftware.dev](https://glaciersoftware.dev/)
- **All Repositories:** [github.com/ian-cowley](https://github.com/ian-cowley)
- **GitHub Sponsors:** [github.com/sponsors/ian-cowley](https://github.com/sponsors/ian-cowley)
- **Buy Me a Coffee:** [buymeacoffee.com/glaciersoftware](https://buymeacoffee.com/glaciersoftware)
