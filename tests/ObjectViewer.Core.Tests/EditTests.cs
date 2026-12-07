using System.Globalization;
using ObjectViewer.Core.Editing;
using ObjectViewer.Core.Graph;
using ObjectViewer.TestModels;
using Xunit;

namespace ObjectViewer.Core.Tests;

public sealed class EditTests
{
    private static InspectionOptions Editable(
        EditPolicyMode policy = EditPolicyMode.PublicSetters,
        Func<InspectionOptions, InspectionOptions>? configure = null)
    {
        var options = Viewer.Invariant(o => o with { EditPolicy = policy });
        return configure?.Invoke(options) ?? options;
    }

    // ---------- Policy gating (FR-120/121) ----------

    [Fact]
    public async Task DefaultPolicy_IsReadOnly_NothingEditable()
    {
        await using var session = Viewer.Start(new EditableMachine());
        var root = session.Root!;
        await Viewer.Expand(session, root);

        Assert.All(root.Children, child => Assert.False(child.CanEdit));
    }

    [Fact]
    public async Task PublicSetters_OnlyPublicSettersEditable()
    {
        await using var session = Viewer.Start(new EditableMachine(), options: Editable());
        var root = session.Root!;
        await Viewer.Expand(session, root);

        Assert.True(Viewer.Child(root, "Speed").CanEdit);
        Assert.True(Viewer.Child(root, "Timeout").CanEdit);
        Assert.True(Viewer.Child(root, "Volume").CanEdit);
        Assert.True(Viewer.Child(root, "Home").CanEdit);

        Assert.False(Viewer.Child(root, "ReadOnlyLabel").CanEdit);      // getter-only
        Assert.False(Viewer.Child(root, "ArchiveTag").CanEdit);         // private setter
        Assert.False(Viewer.Child(root, "ApiKey").CanEdit);             // sensitive
        Assert.True(Viewer.Child(root, "ThrowingSetter").CanEdit);      // public setter that throws
    }

    [Fact]
    public async Task ExplicitlyAllowed_OnlyAnnotatedMembersEditable()
    {
        await using var session = Viewer.Start(
            new EditableMachine(), options: Editable(EditPolicyMode.ExplicitlyAllowedMembers));
        var root = session.Root!;
        await Viewer.Expand(session, root);

        Assert.True(Viewer.Child(root, "Whitelisted").CanEdit);
        Assert.False(Viewer.Child(root, "Speed").CanEdit);
        Assert.False(Viewer.Child(root, "ArchiveTag").CanEdit);
    }

    [Fact]
    public async Task FullTrust_AllowsPrivateSetters()
    {
        await using var session = Viewer.Start(
            new EditableMachine(), options: Editable(EditPolicyMode.FullTrust));
        var root = session.Root!;
        await Viewer.Expand(session, root);

        Assert.True(Viewer.Child(root, "ArchiveTag").CanEdit);      // private setter, FullTrust
        Assert.True(Viewer.Child(root, "Speed").CanEdit);
        Assert.False(Viewer.Child(root, "ApiKey").CanEdit);         // sensitive is never editable
    }

    [Fact]
    public async Task FullTrust_WithNonPublicMembers_PrivateFieldEditable()
    {
        await using var session = Viewer.Start(
            new EditableMachine(),
            options: Editable(EditPolicyMode.FullTrust, o => o with { ShowNonPublicMembers = true }));
        var root = session.Root!;
        await Viewer.Expand(session, root);

        Assert.True(Viewer.Child(root, "_counter").CanEdit);
    }

    // ---------- Write path (FR-122/124/125) ----------

    [Fact]
    public async Task WriteAsync_Int_AppliesAndReReads()
    {
        var machine = new EditableMachine();
        await using var session = Viewer.Start(machine, options: Editable());
        var root = session.Root!;
        await Viewer.Expand(session, root);
        var speed = Viewer.Child(root, "Speed");

        var result = await session.Explorer.WriteAsync(speed, "2400", CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(2400, machine.Speed);
        Assert.True(speed.HasChanged);
        Assert.Contains("2400", speed.Display.Text);
    }

    [Fact]
    public async Task WriteAsync_ReadOnlyPolicy_RejectsAndLeavesObjectUntouched()
    {
        var machine = new EditableMachine();
        await using var session = Viewer.Start(machine);
        var root = session.Root!;
        await Viewer.Expand(session, root);
        var speed = Viewer.Child(root, "Speed");

        var result = await session.Explorer.WriteAsync(speed, "2400", CancellationToken.None);

        Assert.Equal(NodeEditOutcome.NotEditable, result.Outcome);
        Assert.Equal(1200, machine.Speed);
    }

    [Fact]
    public async Task WriteAsync_ConversionFailed_ValueUntouched()
    {
        var machine = new EditableMachine();
        await using var session = Viewer.Start(machine, options: Editable());
        var root = session.Root!;
        await Viewer.Expand(session, root);
        var speed = Viewer.Child(root, "Speed");

        var result = await session.Explorer.WriteAsync(speed, "abc", CancellationToken.None);

        Assert.Equal(NodeEditOutcome.ConversionFailed, result.Outcome);
        Assert.False(string.IsNullOrEmpty(result.Error));
        Assert.Equal(1200, machine.Speed);
    }

    [Fact]
    public async Task WriteAsync_SetterThrows_ErrorIsolatedOnNodeOnly()
    {
        var machine = new EditableMachine();
        await using var session = Viewer.Start(machine, options: Editable());
        var root = session.Root!;
        await Viewer.Expand(session, root);
        var throwing = Viewer.Child(root, "ThrowingSetter");

        var result = await session.Explorer.WriteAsync(throwing, "value", CancellationToken.None);

        Assert.Equal(NodeEditOutcome.SetterFailed, result.Outcome);
        Assert.Contains("machine locked", result.Error);
        Assert.NotNull(throwing.Error);
        Assert.Equal("EditFailed", throwing.Error.ErrorCode);

        // The viewer itself must stay fully usable after the failure (FR-124).
        var refresh = await session.Explorer.RefreshAsync(root, RefreshScope.Node, CancellationToken.None);
        Assert.True(refresh.RefreshedCount > 0);
    }

    [Fact]
    public async Task WriteAsync_SensitiveNode_RejectedEvenWithFullTrust()
    {
        var machine = new EditableMachine();
        await using var session = Viewer.Start(machine, options: Editable(EditPolicyMode.FullTrust));
        var root = session.Root!;
        await Viewer.Expand(session, root);
        var apiKey = Viewer.Child(root, "ApiKey");

        var result = await session.Explorer.WriteAsync(apiKey, "new-key", CancellationToken.None);

        Assert.Equal(NodeEditOutcome.NotEditable, result.Outcome);
        Assert.Equal("sk-12345", machine.ApiKey);
    }

    // ---------- Conversions (FR-123) ----------

    [Fact]
    public async Task WriteAsync_NullKeyword_ClearsNullableAndReferenceValues()
    {
        var machine = new EditableMachine();
        await using var session = Viewer.Start(machine, options: Editable());
        var root = session.Root!;
        await Viewer.Expand(session, root);

        var timeout = Viewer.Child(root, "Timeout");
        Assert.True((await session.Explorer.WriteAsync(timeout, "null", CancellationToken.None)).Success);
        Assert.Null(machine.Timeout);
        Assert.Equal("null", timeout.Display.Text);

        Assert.True((await session.Explorer.WriteAsync(timeout, "45", CancellationToken.None)).Success);
        Assert.Equal(45, machine.Timeout);

        var label = Viewer.Child(root, "Label");
        Assert.True((await session.Explorer.WriteAsync(label, "null", CancellationToken.None)).Success);
        Assert.Null(machine.Label);
    }

    [Fact]
    public async Task WriteAsync_NullOnNonNullableType_Fails()
    {
        var machine = new EditableMachine();
        await using var session = Viewer.Start(machine, options: Editable());
        var root = session.Root!;
        await Viewer.Expand(session, root);

        var result = await session.Explorer.WriteAsync(Viewer.Child(root, "Speed"), "null", CancellationToken.None);

        Assert.Equal(NodeEditOutcome.ConversionFailed, result.Outcome);
        Assert.Equal(1200, machine.Speed);
    }

    [Fact]
    public async Task WriteAsync_EnumByNameAndStringRoundTrip()
    {
        var machine = new EditableMachine();
        await using var session = Viewer.Start(machine, options: Editable());
        var root = session.Root!;
        await Viewer.Expand(session, root);

        var volume = Viewer.Child(root, "Volume");
        Assert.True((await session.Explorer.WriteAsync(volume, "veryloud", CancellationToken.None)).Success);
        Assert.Equal(BarkVolume.VeryLoud, machine.Volume);

        var label = Viewer.Child(root, "Label");
        Assert.True((await session.Explorer.WriteAsync(label, "  spaced  ", CancellationToken.None)).Success);
        Assert.Equal("  spaced  ", machine.Label); // strings keep their raw text
    }

    [Fact]
    public async Task WriteAsync_CultureAwareDecimal()
    {
        var machine = new EditableMachine();
        var options = InspectionOptions.SafeDefault with
        {
            EditPolicy = EditPolicyMode.PublicSetters,
            Culture = new CultureInfo("de-DE"),
        };
        await using var session = Viewer.Start(machine, options: options);
        var root = session.Root!;
        await Viewer.Expand(session, root);

        var result = await session.Explorer.WriteAsync(Viewer.Child(root, "Price"), "1234,56", CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(1234.56m, machine.Price);
    }

    [Fact]
    public async Task WriteAsync_TypeConverterStruct()
    {
        var machine = new EditableMachine();
        await using var session = Viewer.Start(machine, options: Editable());
        var root = session.Root!;
        await Viewer.Expand(session, root);

        var result = await session.Explorer.WriteAsync(Viewer.Child(root, "Home"), "30, 40", CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(new MachinePoint(30, 40), machine.Home);
    }

    [Fact]
    public async Task WriteAsync_CustomConverterTakesPrecedence()
    {
        var machine = new EditableMachine();
        await using var session = InspectionSessionFactory.Start(new InspectionRequest
        {
            RootName = "root",
            Value = machine,
            Options = Editable(),
            CustomEditConverters = [new UpperCaseLabelConverter()],
        });
        var root = session.Root!;
        await Viewer.Expand(session, root);

        var result = await session.Explorer.WriteAsync(Viewer.Child(root, "Label"), "anything", CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal("ANYTHING", machine.Label);
    }

    [Fact]
    public async Task WriteAsync_ReplacedStructuralValue_InvalidatesLoadedChildren()
    {
        var machine = new EditableMachine();
        await using var session = Viewer.Start(machine, options: Editable());
        var root = session.Root!;
        await Viewer.Expand(session, root);
        var home = Viewer.Child(root, "Home");
        await Viewer.Expand(session, home);
        Assert.True(home.Children.Count > 0);

        var result = await session.Explorer.WriteAsync(home, "30, 40", CancellationToken.None);

        Assert.True(result.Success);
        Assert.Empty(home.Children);                                  // old children dropped
        Assert.Equal(NodeLoadState.NotLoaded, home.LoadState);      // next expansion reloads
    }

    // ---------- Edit text pre-fill ----------

    [Theory]
    [InlineData(null, "null")]
    [InlineData(true, "true")]
    [InlineData(BarkVolume.VeryLoud, "VeryLoud")]
    public void ToEditString_ProducesEditableText(object? value, string expected)
        => Assert.Equal(expected, EditValueParser.ToEditString(value, CultureInfo.InvariantCulture));

    [Fact]
    public void ToEditString_DateTimeUsesIsoLikeFormat()
    {
        var text = EditValueParser.ToEditString(
            new DateTime(2026, 11, 12, 10, 30, 0), CultureInfo.InvariantCulture);
        Assert.Equal("2026-11-12T10:30:00", text);
    }

    [Fact]
    public void TryParse_NumericInvariantRoundTrip()
    {
        Assert.True(EditValueParser.TryParse(typeof(int), " -42 ", CultureInfo.InvariantCulture, out var i, out _));
        Assert.Equal(-42, i);

        Assert.True(EditValueParser.TryParse(typeof(decimal), "1234.56", CultureInfo.InvariantCulture, out var d, out _));
        Assert.Equal(1234.56m, d);

        Assert.False(EditValueParser.TryParse(typeof(int), "1.5", CultureInfo.InvariantCulture, out _, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    // ---------- Edit-blocked reasons (FR-121, display-only) ----------

    [Fact]
    public async Task EditBlockedReason_ReadOnlyPolicy_ExplainsPolicy()
    {
        await using var session = Viewer.Start(new EditableMachine());
        var root = session.Root!;
        await Viewer.Expand(session, root);

        Assert.Equal("编辑策略为 ReadOnly(当前会话只读)", Viewer.Child(root, "Speed").EditBlockedReason);
    }

    [Fact]
    public async Task EditBlockedReason_PublicSetters_NoSetterVsPrivateSetterVsSensitive()
    {
        await using var session = Viewer.Start(new EditableMachine(), options: Editable());
        var root = session.Root!;
        await Viewer.Expand(session, root);

        Assert.Null(Viewer.Child(root, "Speed").EditBlockedReason);                    // editable → no reason
        Assert.Equal("成员没有 setter", Viewer.Child(root, "ReadOnlyLabel").EditBlockedReason);
        Assert.Equal("编辑策略 PublicSetters 要求公共 setter", Viewer.Child(root, "ArchiveTag").EditBlockedReason);
        Assert.Equal("敏感成员在任何编辑策略下都不可编辑", Viewer.Child(root, "ApiKey").EditBlockedReason);
    }

    [Fact]
    public async Task EditBlockedReason_ExplicitAllow_ExplainsWhitelist()
    {
        await using var session = Viewer.Start(
            new EditableMachine(), options: Editable(EditPolicyMode.ExplicitlyAllowedMembers));
        var root = session.Root!;
        await Viewer.Expand(session, root);

        Assert.Null(Viewer.Child(root, "Whitelisted").EditBlockedReason);
        Assert.Equal("编辑策略要求 [ObjectViewerEditable] 标记", Viewer.Child(root, "Speed").EditBlockedReason);
    }

    [Fact]
    public async Task EditBlockedReason_ReadError_ExplainsIsolation()
    {
        await using var session = Viewer.Start(new ThrowingGetter(), options: Editable());
        var root = session.Root!;
        await Viewer.Expand(session, root);

        Assert.Equal("读取失败的成员不可编辑", Viewer.Child(root, "Broken").EditBlockedReason);
    }

    [Fact]
    public async Task EditBlockedReason_StructuralNodes_CarryNoReason()
    {
        var order = new Order { Items = [new OrderItem { ItemId = 1 }] };
        await using var session = Viewer.Start(order, options: Editable());
        var root = session.Root!;
        await Viewer.Expand(session, root);
        var items = Viewer.Child(root, "Items");
        await Viewer.Expand(session, items);

        Assert.Null(items.EditBlockedReason);                 // editable member node → no reason
        Assert.Null(Viewer.Item(items, 0).EditBlockedReason);  // structural collection item → never carries a reason
    }

    // ---------- Dropdown choices (enum/bool editors) ----------

    [Fact]
    public void GetEditChoices_EnumBoolAndNullable()
    {
        Assert.Equal(new[] { "true", "false" }, EditValueParser.GetEditChoices(typeof(bool)));
        Assert.Equal(new[] { "null", "true", "false" }, EditValueParser.GetEditChoices(typeof(bool?)));
        Assert.Equal(new[] { "Silent", "Quiet", "Loud", "VeryLoud" }, EditValueParser.GetEditChoices(typeof(BarkVolume)));
        Assert.Equal(
            new[] { "null", "Silent", "Quiet", "Loud", "VeryLoud" },
            EditValueParser.GetEditChoices(typeof(BarkVolume?)));
    }

    [Fact]
    public void GetEditChoices_OtherTypesAndHugeEnumsFallBackToText()
    {
        Assert.Null(EditValueParser.GetEditChoices(typeof(int)));
        Assert.Null(EditValueParser.GetEditChoices(typeof(string)));
        Assert.Null(EditValueParser.GetEditChoices(typeof(DateTime)));
        Assert.Null(EditValueParser.GetEditChoices(typeof(BigEnum))); // >64 names → free text
        Assert.Null(EditValueParser.GetEditChoices(null));
    }

    // ---------- Undo / Redo (Ctrl+Z/Ctrl+Y; replays go through the write pipeline) ----------

    [Fact]
    public async Task UndoRedo_RoundTripRestoresValues()
    {
        var machine = new EditableMachine();
        await using var session = Viewer.Start(machine, options: Editable());
        var root = session.Root!;
        await Viewer.Expand(session, root);
        var speed = Viewer.Child(root, "Speed");

        Assert.True((await session.Explorer.WriteAsync(speed, "2400", CancellationToken.None)).Success);
        Assert.True((await session.Explorer.WriteAsync(speed, "3600", CancellationToken.None)).Success);
        Assert.Equal(3600, machine.Speed);

        Assert.True((await session.Explorer.UndoAsync(CancellationToken.None)).Success);
        Assert.Equal(2400, machine.Speed);

        Assert.True((await session.Explorer.UndoAsync(CancellationToken.None)).Success);
        Assert.Equal(1200, machine.Speed); // the original value

        // Nothing left to undo, but both edits are redoable.
        Assert.False(session.EditJournal.CanUndo);
        Assert.True(session.EditJournal.CanRedo);
        Assert.True((await session.Explorer.RedoAsync(CancellationToken.None)).Success);
        Assert.Equal(2400, machine.Speed);
    }

    [Fact]
    public async Task Undo_LifoAcrossDifferentMembers()
    {
        var machine = new EditableMachine();
        await using var session = Viewer.Start(machine, options: Editable());
        var root = session.Root!;
        await Viewer.Expand(session, root);

        await session.Explorer.WriteAsync(Viewer.Child(root, "Speed"), "2400", CancellationToken.None);
        await session.Explorer.WriteAsync(Viewer.Child(root, "Label"), "x1", CancellationToken.None);

        Assert.True((await session.Explorer.UndoAsync(CancellationToken.None)).Success);
        Assert.Equal("machine-01", machine.Label); // last edit reverted first
        Assert.Equal(2400, machine.Speed);

        Assert.True((await session.Explorer.UndoAsync(CancellationToken.None)).Success);
        Assert.Equal(1200, machine.Speed);
    }

    [Fact]
    public async Task Undo_NewEditTruncatesRedoTail()
    {
        var machine = new EditableMachine();
        await using var session = Viewer.Start(machine, options: Editable());
        var root = session.Root!;
        await Viewer.Expand(session, root);
        var speed = Viewer.Child(root, "Speed");

        await session.Explorer.WriteAsync(speed, "2400", CancellationToken.None);
        await session.Explorer.WriteAsync(speed, "3600", CancellationToken.None);
        await session.Explorer.UndoAsync(CancellationToken.None); // back to 2400

        // A new edit after an undo discards the abandoned redo branch.
        await session.Explorer.WriteAsync(speed, "800", CancellationToken.None);
        Assert.False(session.EditJournal.CanRedo);
        Assert.Equal(800, machine.Speed);

        await session.Explorer.UndoAsync(CancellationToken.None);
        Assert.Equal(2400, machine.Speed);
    }

    [Fact]
    public async Task Journal_FailedWritesAreNotRecorded()
    {
        var machine = new EditableMachine();
        await using var session = Viewer.Start(machine, options: Editable());
        var root = session.Root!;
        await Viewer.Expand(session, root);

        await session.Explorer.WriteAsync(Viewer.Child(root, "Speed"), "abc", CancellationToken.None);            // conversion failed
        await session.Explorer.WriteAsync(Viewer.Child(root, "ThrowingSetter"), "x", CancellationToken.None);     // setter failed

        Assert.Equal(0, session.EditJournal.Count);
        Assert.False(session.EditJournal.CanUndo);
        Assert.False(session.EditJournal.CanRedo);
    }

    /// <summary>Custom converter that upper-cases every string member value (FR-123/131).</summary>
    private sealed class UpperCaseLabelConverter : IEditValueConverter
    {
        public int Priority => 100;

        public string Name => "UpperCaseLabel";

        public bool TryConvert(string text, Type targetType, CultureInfo culture, out object? value, out string? error)
        {
            if (targetType != typeof(string))
            {
                value = null;
                error = null;
                return false;
            }
            value = text.ToUpperInvariant();
            error = null;
            return true;
        }
    }

    /// <summary>A member whose getter always throws: isolated read error must explain non-editability.</summary>
    private sealed class ThrowingGetter
    {
        public string Broken
        {
            get => throw new InvalidOperationException("unreadable");
            set { }
        }
    }

    private enum BigEnum
    {
        E00, E01, E02, E03, E04, E05, E06, E07, E08, E09, E10, E11, E12, E13, E14, E15,
        E16, E17, E18, E19, E20, E21, E22, E23, E24, E25, E26, E27, E28, E29, E30, E31,
        E32, E33, E34, E35, E36, E37, E38, E39, E40, E41, E42, E43, E44, E45, E46, E47,
        E48, E49, E50, E51, E52, E53, E54, E55, E56, E57, E58, E59, E60, E61, E62, E63,
        E64,
    }
}
