# Changelog

All notable changes to `Glacier.Bundle` are documented here.

## v1.2.1 (2026-12-15)

- Aligned `Glacier.Vector` (`2.0.0`) package dependency.

## v1.2.0 (2026-12-09)

- **Surprisal-Weighted Context Compaction (`CompactionStrategy.EntropyPrune`):** Added `ITokenSurprisalScorer`, fast offline `AdaptiveMarkovSurprisalScorer`, and `TokenBudget.PruneByEntropy` integrated into `CompactingBundleBuilder` so high-information tokens (errors, identifiers, unique facts) are preserved while repetitive boilerplate is pruned under tight token budgets.
- **Native AOT & Verification:** Zero-warning Release build and full unit test coverage in `EntropyPruneTests`.

## v1.1.3

- Aligned `Glacier.Vector` (`1.5.0`) package dependency.

## v1.1.2

- Aligned `Glacier.DocTree` (`1.3.2`), `Glacier.Graph` (`1.3.0`), `Glacier.Polaris` (`1.2.7`), and `Glacier.Vector` (`1.4.0`) package dependencies.

## v1.1.1

- Updated package dependency alignment and build validation across `Glacier.DocTree`, `Glacier.Graph`, `Glacier.Polaris`, and `Glacier.Vector`.

## v1.1.0

- **Reservation-Aware `TokenBudget` Enforcement:** `CompactingBundleBuilder` honors `TokenBudget.AvailableBudget` (`TotalBudget - ReservedTokens`) and per-section `BundleSection.StrategyOverride` across `StrictPrune`, `HeadTailTruncate`, and `ProportionalDecay`.
- **Span-Backed `IBufferWriter<char>` Output & Native AOT:** Added `CompactingBundleBuilder.WriteTo(IBufferWriter<char>)` with `<IsAotCompatible>true</IsAotCompatible>` and warning-free compilation.
- **Storage Dependency Upgrades:** Upgraded `Glacier.DocTree`, `Glacier.Graph`, and `Glacier.Vector`.
