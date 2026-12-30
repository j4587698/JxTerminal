using AwAUI.UI;
using JxTerminal.Models;

namespace JxTerminal.Stores;

/// <summary>Form state of the snippet editor dialog (new snippet, edit, or "save history as snippet").</summary>
public sealed class SnippetDraft
{
    private readonly State<string> _name;
    private readonly State<string> _command;

    public SnippetDraft(SnippetItem? existing, bool isNew)
    {
        Target = isNew ? null : existing;
        _name = new State<string>(existing?.Name ?? string.Empty);
        _command = new State<string>(existing?.Command ?? string.Empty);
    }

    /// <summary>The snippet being edited; null when the draft creates a new one.</summary>
    public SnippetItem? Target { get; }

    public bool IsNew => Target == null;

    public string TitleKey => IsNew ? "NewSnippet" : "EditSnippet";

    public string Name { get => _name.Value; set => _name.Value = value ?? string.Empty; }
    public string Command { get => _command.Value; set => _command.Value = value ?? string.Empty; }

    public bool CanSave => !string.IsNullOrWhiteSpace(Name) && !string.IsNullOrWhiteSpace(Command);
}
