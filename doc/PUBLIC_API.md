# ObjectViewer SDK — Public API checklist

- **Version**: 1.0.0 (internal landing)
- **Status**: Stable candidates for host embedding; freeze before external NuGet publish (PRD-SDK SDK-D08)
- **Source**: [`PRD-SDK.md`](PRD-SDK.md) §5

## Stability levels

| Level | Meaning |
|---|---|
| **Stable** | Hosts may depend on this for SDK 1.0; breaking changes require major bump |
| **Supported** | Documented and tested; minor signature tweaks allowed with release notes |
| **Internal / Demo** | No compatibility promise |

---

## ObjectViewer.Core — Stable candidates

### Session & request

| Type | Notes |
|---|---|
| `InspectionRequest` | Root entry: value, options, custom adapters/formatters/converters, **SensitivePolicy**, **MemberPolicy** |
| `InspectionOptions` / `InspectionOptions.SafeDefault` | Immutable options snapshot |
| `InspectionSession` | Session lifetime, diagnostics, registries |
| `InspectionSessionFactory.Start` | Preferred Core entry without UI |
| `EditPolicyMode` / `ReferenceMode` | Policy enums |
| `CollectionCursor` | Paging cursor |

### Extension points

| Type | Notes |
|---|---|
| `IObjectAdapter` + descriptor records | Custom type handling |
| `IObjectValueFormatter` / `FormatterRegistry` | Value display |
| `IEditValueConverter` / `EditValueParser` | Text → value for edits |
| `IMemberPolicy` / `DefaultMemberPolicy` | Visibility + edit gate |
| `ISensitiveDataPolicy` / `DefaultSensitiveDataPolicy` | Masking rules |
| `ObjectViewerSensitiveAttribute` / `ObjectViewerEditableAttribute` / `ObjectViewerIgnoreAttribute` | Declarative marks |
| `ObjectViewerDefaults` | Default adapter/formatter sets |

### Observation model

| Type | Notes |
|---|---|
| `ObjectNode` | Read-oriented observation node |
| `ObjectPath` + path segments | Display + stable paths |
| `ObjectNodeKind` / `ObjectValueKind` / `NodeLoadState` / `NodeLoadOutcome` | Node taxonomy |
| `NodeError` / `NodeLoadResult` / `NodeEditResult` / `NodeEditOutcome` | Load/edit outcomes |
| `ValueDisplay` / `ValueDisplayFormat` | Formatted display |

### Diagnostics features

| Type | Notes |
|---|---|
| `NodeSearch` / `SearchQuery` / `SearchResult` / `SearchField` | Loaded-node search |
| `DeepSearchService` + related records | Bounded deep search |
| `RefreshScope` / `NodeRefreshResult` | Manual refresh |
| `ExternalChangesDetected` event + `ExternalChange` / `ExternalChangesEventArgs` | INPC/INCC change batches (FR-103; opt-in `InspectionOptions.AutoRefreshOnNotify`) |
| `SnapshotBuilder` / `SnapshotDiffer` / `ObjectSnapshot*` | In-memory snapshot + diff |
| `DiagnosticsCollector` / `DiagnosticEvent` | Anonymous diagnostics (no raw secrets) |

### Data-source contracts (implementations in Extensions)

| Type | Notes |
|---|---|
| `IObjectDataSourceProvider` | Provider abstraction |
| `DataSourceDescriptor` / `DataSourceLoadOptions` / `DataSourceLoadResult` / `DataSourceOrigin` | Load contracts |
| `DataSourceException` | Import failures |

### Supported (usable, may refine)

- Concrete default adapters (`NullAdapter`, `ListAdapter`, `DictionaryAdapter`, …)
- `ObjectGraphExplorer` when obtained from a session
- `ObjectAdapterRegistry`, `ObjectIdentityMap`, `TypeMetadataCache`, `MemberAccessor`

---

## ObjectViewer.Wpf — Stable candidates

| Type | Notes |
|---|---|
| `ObjectViewerControl` | Embeddable control; `SetRootAsync(InspectionRequest)` |
| `ObjectViewerControl.ViewModel` | Access to `ObjectViewerViewModel` |

### Supported

| Type | Notes |
|---|---|
| `ObjectViewerViewModel` | Commands for search / refresh / snapshot / edit / copy |
| `ObjectNodeViewModel` / `VisibleNodeCollection` / `VisibleObjectNode` | Projection helpers |
| `SnapshotRecord` / `SearchResultItem` / `DiffResultItem` | UI result DTOs |

Hosts should depend on **capabilities** (set root, search, refresh, snapshot, edit) rather than private command method names.

---

## ObjectViewer.Extensions — Stable candidates

| Type | Notes |
|---|---|
| `DataSourceImportService` | `ImportFileAsync` / `ImportTextAsync` / `ImportQueryAsync` |
| `JsonDataSourceProvider` / `YamlDataSourceProvider` / `XmlDataSourceProvider` / `CsvDataSourceProvider` | Built-in file/text providers |
| `AdoNetDataSourceProvider` / `SqliteDataSourceProvider` | DB query import (FR-146); any ADO.NET `DbProviderFactory` |
| `DatabaseQueryRequest` / `DatabaseQueryResult` / `DbColumnInfo` | Query payload + materialized result |
| `ObjectViewerFormatAdapters` | Adapters to register after import |

### Supported

- Format-specific adapters (`JsonNodeAdapter`, `YamlValueAdapter`, `XElementAdapter`, …)
- `YamlValue` / `YamlModelBuilder` (YAML materialization helpers)

---

## Explicitly excluded (Internal / Demo)

| Item | Reason |
|---|---|
| `ObjectViewer.Demo` / `SampleLibrary` / sample JSON manifests | Validation shell only |
| `ObjectViewer.MinimalHost` | Sample, not a package |
| `ObjectViewer.TestModels` | Test/demo graphs only |
| Undocumented `internal` members | No promise |

---

## Versioning reminder

- **Major**: breaking Stable API or loosening security defaults without an opt-in switch
- **Minor**: new capabilities; tightening masks; Supported tweaks (release notes required)
- **Patch**: bug fixes
