# ObjectViewer SDK

Embeddable .NET runtime object inspector for WPF hosts.

Inspect any `object?` with lazy loading, cycle detection, sensitive-value masking, search, refresh, in-memory snapshots/diff, and controlled editing — without writing a dedicated details page per type.

Product scope: [`doc/PRD-SDK.md`](doc/PRD-SDK.md). Capability semantics: [`doc/PRD.md`](doc/PRD.md).

## Packages

| Package | Required? | Purpose |
|---|---|---|
| `ObjectViewer.Core` | Yes | UI-free inspection session, adapters, policies, paths, search, snapshots, editing |
| `ObjectViewer.Wpf` | For WPF UI | `ObjectViewerControl` + view-model projection |
| `ObjectViewer.Extensions` | Optional | JSON / YAML / XML / CSV import + format adapters |

**Not an SDK deliverable:** `ObjectViewer.Demo` (Studio shell) and `SampleLibrary`. Production hosts must not reference the Demo project.

## Minimal embed (WPF)

```xml
<!-- MainWindow.xaml -->
<ov:ObjectViewerControl x:Name="Viewer"
  xmlns:ov="clr-namespace:ObjectViewer.Wpf.Controls;assembly=ObjectViewer.Wpf" />
```

```csharp
using ObjectViewer.Core.Graph;

await Viewer.SetRootAsync(new InspectionRequest
{
    RootName = "target",
    Value = myObject,
    // Options omitted => InspectionOptions.SafeDefault (read-only)
});
```

Working sample (Core + Wpf only): [`samples/MinimalHost`](samples/MinimalHost).

### Enable controlled editing

```csharp
await Viewer.SetRootAsync(new InspectionRequest
{
    RootName = "machine",
    Value = machine,
    Options = InspectionOptions.SafeDefault with
    {
        EditPolicy = EditPolicyMode.PublicSetters, // or ExplicitlyAllowedMembers / FullTrust
    },
});
```

Use writable policies only in trusted diagnostic environments. Setter failures stay local to the node; audit/diagnostic events never log raw values.

### Optional file import

```csharp
using ObjectViewer.Extensions;

var import = new DataSourceImportService();
var loaded = await import.ImportFileAsync(path);

await Viewer.SetRootAsync(new InspectionRequest
{
    RootName = Path.GetFileName(path),
    Value = loaded.Value,
    CustomAdapters = ObjectViewerFormatAdapters.All,
});
```

Import is a one-shot materialization; reload by importing again.

## Safe defaults

`InspectionOptions.SafeDefault`:

- `EditPolicy = ReadOnly`
- Non-public / static members hidden
- Unknown sequences / `IQueryable` not auto-executed
- Common secret name parts masked (`Password`, `Token`, `ConnectionString`, …) plus `[ObjectViewerSensitive]`

Masking applies on the Viewer path (display, copy via control, search index, snapshots). Hosts that serialize the live object themselves bypass SDK guarantees.

### Recommended option shapes (no factory helpers in 1.0)

```csharp
// Diagnostic lab: public setters, still hide non-public by default
var diagnostic = InspectionOptions.SafeDefault with
{
    EditPolicy = EditPolicyMode.PublicSetters,
};

// Explicit full trust (highest risk — authorize carefully)
var fullTrust = InspectionOptions.SafeDefault with
{
    EditPolicy = EditPolicyMode.FullTrust,
    ShowNonPublicMembers = true,
};
```

## Extensibility

Hosts may register without modifying Core:

- `CustomAdapters` / `CustomFormatters` / `CustomEditConverters` on `InspectionRequest`
- `SensitivePolicy` / `MemberPolicy` for host-specific masking and member gates

```csharp
await Viewer.SetRootAsync(new InspectionRequest
{
    RootName = "order",
    Value = order,
    SensitivePolicy = mySensitivePolicy,
    MemberPolicy = myMemberPolicy,
    CustomAdapters = [new MyOrderAdapter()],
});
```

See [`doc/PUBLIC_API.md`](doc/PUBLIC_API.md) for the Stable / Supported surface.

## Known limitations

1. Synchronous getters cannot be safely aborted; the SDK stops waiting / warns, it does not kill threads.
2. Snapshots capture **loaded** nodes only (masked-safe); they are not a full object-graph dump.
3. First UI stack is WPF only; Core stays UI-agnostic for future hosts.
4. Demo Studio is a validation shell, not a shipping product.
5. Database import, Watch lists, remote proxies, and second UI stacks are out of SDK 1.0.

## Build / test / pack

```bash
dotnet test ObjectViewer.sln
dotnet pack src/ObjectViewer.Core -o artifacts
dotnet pack src/ObjectViewer.Wpf -o artifacts
dotnet pack src/ObjectViewer.Extensions -o artifacts
```

## Docs

| Doc | Role |
|---|---|
| [`doc/PRD-SDK.md`](doc/PRD-SDK.md) | SDK delivery PRD |
| [`doc/PRD.md`](doc/PRD.md) | Capability FR/NFR source |
| [`doc/Proposal.md`](doc/Proposal.md) | Technical design |
| [`doc/PUBLIC_API.md`](doc/PUBLIC_API.md) | Public API checklist |
| [`doc/CHANGELOG.md`](doc/CHANGELOG.md) | Release notes |
