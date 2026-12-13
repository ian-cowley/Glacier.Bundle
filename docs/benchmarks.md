# Glacier.Bundle Empirical Benchmarks

All timings below were measured in `Release` configuration (`-c Release`, `.NET 10.0.16`) on Windows 11 with an AMD Ryzen AI 9 HX 370 (12 cores / 24 threads, Zen 5 AVX-512, 31 GB RAM).

## Measured Results

| Operation | Scope & Configuration | Latency | Throughput | Managed Allocations |
| :--- | :--- | ---: | ---: | ---: |
| `CompactingBundleBuilder.WriteTo` | `512`-token `TokenBudget`, `HeadTailTruncate`, `ArrayBufferWriter<char>` (`10,000` iters after `500` warmups) | `2.11 us/op` | `474,915 ops/s` | `3,256 B/op` |
| `HeuristicTokenEstimator.EstimateTokens` | `1,149`-char input (`10,000` iters) | `< 1 ns/op` | — | `0 B/op` |
| `Glacier.Bundle.Demo` Cold 4-Engine Compile | First-call `BundleBuilder` combining Tabular stub + `VectorIndex` + `GraphStore` (2 hops) + `MarkdownTreeParser` | `31.64 ms` | Cold 1-shot | Includes first-use `ConditionalWeakTable` setup |

## Downstream Engine Latencies

When `BundleBuilder` queries registered stores (`AppendHnswVectorContext`, `AppendCsrGraphTopology`), scratch buffers rent from `ArrayPool<T>.Shared` and search helpers are cached per store via `ConditionalWeakTable`. Typical warm lookup costs match the underlying engines:

- **`HnswVectorIndex.Search` (`Glacier.Vector`):** `14.1 us/query` (`70,899 QPS`, `0 B/query`) on `2k x 128D` vectors.
- **`CsrGraphSearch` MMF BFS (`Glacier.Graph`):** `109.33 us/op` (`9,147 ops/s`, `0 B/op`) on a 50,000-node graph.

## Reproduce Locally

Run the cross-engine sample demo in `Release` mode:

```powershell
dotnet run --project samples/Glacier.Bundle.Demo/Glacier.Bundle.Demo.csproj -c Release
```
