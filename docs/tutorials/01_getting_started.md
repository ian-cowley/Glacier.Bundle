# Tutorial 01: Getting Started with Glacier.Bundle

Compile multi-source prompt context inside a strict token budget in `.NET 10` using `BundleContext`, `TokenBudget`, and `CompactingBundleBuilder`.

## What You Build

You configure a `512`-token budget with proportional compaction, register tabular profile data inside `BundleContext`, add fixed and variable sections, and stream the compiled prompt directly into an `ArrayBufferWriter<char>`.

## Step 1: Create the Project

```powershell
dotnet new console -n BundleQuickstart
cd BundleQuickstart
dotnet add package Glacier.Bundle
```

## Step 2: Assemble and Compact a Prompt Bundle

Replace `Program.cs` with the following code:

```csharp
using System.Buffers;
using Glacier.Bundle.Budgeting;
using Glacier.Bundle.Core;

var context = new BundleContext();
context.RegisterTabularData("Profile", new CustomerProfile("CUST-402", "DeltaCorp Ltd", "Enterprise"));

var budget = new TokenBudget(totalBudget: 512, defaultStrategy: CompactionStrategy.ProportionalDecay);
budget.Reserve(64); // Reserve headroom for instructions or model stop tokens

CustomerProfile customer = context.GetTabularData<CustomerProfile>("Profile");

var builder = new CompactingBundleBuilder(budget, context)
    .BeginBundle($"Customer Escalation: {customer.Name}", priority: int.MaxValue)
    .AddSection(
        name: "SystemInstructions",
        priority: 1000,
        content: "Answer strictly from verified account and SLA facts.",
        isFixed: true)
    .AddSection(
        name: "AccountProfile",
        priority: 200,
        content: $"ID={customer.Id}, Tier={customer.Tier}",
        isFixed: true)
    .AddSection(
        name: "IncidentNotes",
        priority: 50,
        content: string.Join(" ", Enumerable.Repeat("Gateway rate-limit burst observed on EU edge.", 25)),
        strategyOverride: CompactionStrategy.HeadTailTruncate);

var writer = new ArrayBufferWriter<char>();
builder.WriteTo(writer);

Console.WriteLine(writer.WrittenSpan.ToString());

public sealed record CustomerProfile(string Id, string Name, string Tier);
```

## Step 3: Run the Program and Full Cross-Engine Demo

```powershell
dotnet run -c Release
```

To see `BundleBuilder` combine `Glacier.Vector`, `Glacier.Graph`, and `Glacier.DocTree` inside one prompt frame, run the repository demo:

```powershell
dotnet run --project samples/Glacier.Bundle.Demo/Glacier.Bundle.Demo.csproj -c Release
```

## Next Steps

- Read the [User Manual](../manual.md) for `AppendDataFrame`, `AppendGraphTopology`, `AppendCsrGraphTopology`, `AppendDocumentTreeSection`, and custom `ITokenEstimator` implementations.
- Review [Architecture](../architecture.md) for `ConditionalWeakTable` search memoization, `ArrayPool<T>` scratch buffers, and Unicode grapheme-safe truncation.
